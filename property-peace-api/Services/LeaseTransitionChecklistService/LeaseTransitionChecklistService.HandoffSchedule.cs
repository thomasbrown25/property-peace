using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using brownstone_hub_api.Dtos.LeaseTransitionChecklist;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Services.EmailService;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.LeaseTransitionChecklistService
{
    public partial class LeaseTransitionChecklistService
    {
        private const string PickupTimeFormat = "yyyy-MM-dd'T'HH:mm";
        private static readonly TimeSpan EmailClaimDuration = TimeSpan.FromMinutes(10);

        public async Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> SaveHandoffSchedule(long id, SaveHandoffScheduleDto dto)
        {
            var entity = await FindOwned(id);
            if (entity is null) return NotFound<LoadLeaseTransitionChecklistDto>();
            if (entity.Phase != ELeaseTransitionPhase.MoveIn)
                return BadRequest<LoadLeaseTransitionChecklistDto>("Key pickup scheduling is available on move-in checklists.");

            var location = dto.Location?.Trim();
            var instructions = string.IsNullOrWhiteSpace(dto.Instructions) ? null : dto.Instructions.Trim();
            if (string.IsNullOrEmpty(location) || location.Length > 240 || instructions?.Length > 1000)
                return BadRequest<LoadLeaseTransitionChecklistDto>("Enter a pickup location of up to 240 characters and instructions of up to 1,000 characters.");
            var timeZoneId = dto.TimeZone?.Trim();
            if (string.IsNullOrEmpty(timeZoneId) || timeZoneId.Length > 100 ||
                (timeZoneId != "UTC" && !TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out _)) ||
                !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone))
                return BadRequest<LoadLeaseTransitionChecklistDto>("Choose a valid pickup time zone.");
            if (!DateTime.TryParseExact(dto.PickupLocalDateTime, PickupTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localTime))
                return BadRequest<LoadLeaseTransitionChecklistDto>("Enter a valid pickup date and time.");
            if (timeZone.IsInvalidTime(localTime) || timeZone.IsAmbiguousTime(localTime))
                return BadRequest<LoadLeaseTransitionChecklistDto>("That pickup time is skipped or repeated when the clocks change. Choose a different time.");

            var pickupAt = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localTime, timeZone));
            if (entity.HandoffPickupAt == pickupAt && entity.HandoffTimeZone == timeZoneId &&
                entity.HandoffLocation == location && entity.HandoffInstructions == instructions)
                return Success(await MapDetail(entity));
            var current = await MapDetail(entity);
            if (current.HandoffSchedule?.Revision != dto.ExpectedScheduleRevision)
                return Conflict<LoadLeaseTransitionChecklistDto>("The pickup or tenant recipients changed. Refresh and review the current details before saving.");
            if (GetEmailStatus(entity) == "sending")
                return Conflict<LoadLeaseTransitionChecklistDto>("The pickup email is being sent. Try rescheduling after it finishes.");

            var task = entity.Items.SingleOrDefault(x => x.Key == "confirm-handoff");
            if (task is null) return NotFound<LoadLeaseTransitionChecklistDto>();

            entity.HandoffPickupAt = pickupAt;
            entity.HandoffTimeZone = timeZoneId;
            entity.HandoffLocation = location;
            entity.HandoffInstructions = instructions;
            entity.HandoffEmailStatus = null;
            entity.HandoffEmailClaimedAt = null;
            entity.HandoffEmailedRecipients = null;
            task.Status = ELeaseTransitionItemStatus.Done;
            task.NotApplicableReason = null;
            task.CompletedAt ??= DateTime.UtcNow;
            entity.UpdatedAt = DateTime.UtcNow;

            try
            {
                await _context.SaveChangesAsync();
                return Success(await MapDetail(entity));
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict<LoadLeaseTransitionChecklistDto>("The checklist changed while the pickup was being saved. Refresh and try again.");
            }
        }

        public async Task<ServiceResponse<LoadLeaseTransitionChecklistDto>> EmailHandoffSchedule(long id, SendHandoffScheduleEmailDto dto)
        {
            var entity = await FindOwned(id);
            if (entity is null) return NotFound<LoadLeaseTransitionChecklistDto>();
            var detail = await MapDetail(entity);
            var schedule = detail.HandoffSchedule;
            if (schedule is null) return BadRequest<LoadLeaseTransitionChecklistDto>("Save a move-in pickup before emailing tenants.");
            if (schedule.Revision != dto.ScheduleRevision)
                return Conflict<LoadLeaseTransitionChecklistDto>("The pickup or tenant recipients changed. Review the updated details before sending.");
            if (detail.HandoffRecipients.Count == 0)
                return BadRequest<LoadLeaseTransitionChecklistDto>("The linked lease has no tenants with an email address.");
            if (schedule.EmailStatus is "sent" or "sending" or "needsReview")
                return Success(detail);

            var sentRecipients = GetEmailedRecipientKeys(entity);
            var recipients = detail.HandoffRecipients.Where(recipient => !sentRecipients.Contains(RecipientKey(recipient.Email))).ToList();
            var claim = DateTimeOffset.UtcNow;
            entity.HandoffEmailClaimedAt = claim;
            entity.HandoffEmailStatus = "sending";
            entity.UpdatedAt = claim.UtcDateTime;
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict<LoadLeaseTransitionChecklistDto>("The checklist changed before the pickup email could be sent. Refresh and try again.");
            }

            var status = "sent";
            foreach (var recipient in recipients)
            {
                if (claim <= DateTimeOffset.UtcNow - EmailClaimDuration)
                {
                    status = "needsReview";
                    break;
                }
                try
                {
                    var message = BuildHandoffEmail(detail, schedule);
                    var submission = await _email.SubmitEmailAsync(recipient.Email, "Your move-in key pickup", message.Html, message.Text);
                    if (!submission.Accepted)
                    {
                        if (submission.ErrorCode == EmailSubmissionResult.UnknownOutcomeErrorCode)
                        {
                            status = "needsReview";
                            break;
                        }
                        status = "failed";
                        continue;
                    }
                }
                catch (Exception)
                {
                    // The provider may have accepted the request before the connection failed.
                    status = "needsReview";
                    break;
                }

                sentRecipients.Add(RecipientKey(recipient.Email));
                if (!await UpdateHandoffEmailState(entity, claim, sentRecipients, "sending"))
                    return Conflict<LoadLeaseTransitionChecklistDto>("The pickup changed while the email was being sent. Refresh to see the current details.");
            }

            if (!await UpdateHandoffEmailState(entity, claim, sentRecipients, status))
                return Conflict<LoadLeaseTransitionChecklistDto>("The pickup changed while the email was being sent. Refresh to see the current details.");
            return Success(await MapDetail(entity));
        }

        private async Task<bool> UpdateHandoffEmailState(LeaseTransitionChecklist entity, DateTimeOffset claim, HashSet<string> sentRecipients, string status)
        {
            var sent = string.Join(',', sentRecipients);
            DateTimeOffset? currentClaim = status == "sending" ? claim : null;
            if (_context.Database.IsRelational())
            {
                var updated = await _context.LeaseTransitionChecklists
                    .Where(x => x.Id == entity.Id && x.OrganizationId == entity.OrganizationId && x.HandoffEmailClaimedAt == claim)
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.HandoffEmailedRecipients, sent)
                        .SetProperty(x => x.HandoffEmailStatus, status)
                        .SetProperty(x => x.HandoffEmailClaimedAt, currentClaim));
                await _context.Entry(entity).ReloadAsync();
                return updated == 1;
            }

            await _context.Entry(entity).ReloadAsync();
            if (entity.HandoffEmailClaimedAt != claim) return false;
            entity.HandoffEmailedRecipients = sent;
            entity.HandoffEmailStatus = status;
            entity.HandoffEmailClaimedAt = currentClaim;
            try
            {
                await _context.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }

        private async Task<LoadLeaseTransitionChecklistDto> MapDetail(LeaseTransitionChecklist entity)
        {
            var detail = Map(entity);
            if (entity.Phase != ELeaseTransitionPhase.MoveIn || entity.LeaseId is not long leaseId)
            {
                detail.HandoffSchedule = MapHandoffSchedule(entity, []);
                return detail;
            }

            var lease = await _context.Leases.AsNoTracking().Where(x => x.Id == leaseId &&
                    x.OrganizationId == entity.OrganizationId && !x.IsDeleted &&
                    x.Unit.PropertyId == entity.PropertyId && (entity.UnitId == null || x.UnitId == entity.UnitId))
                .Select(x => new
                {
                    x.StartDate,
                    Tenants = x.TenantLeases.Where(link => link.Tenant.OrganizationId == entity.OrganizationId &&
                            !link.Tenant.IsDeleted && link.Tenant.Email != null)
                        .OrderBy(link => link.TenantId)
                        .Select(link => new { link.Tenant.Firstname, link.Tenant.Lastname, link.Tenant.Email }).ToList()
                }).SingleOrDefaultAsync();
            if (lease is not null)
            {
                detail.LeaseStartDate = lease.StartDate;
                detail.HandoffRecipients = lease.Tenants
                    .Select(x => new HandoffRecipientDto($"{x.Firstname} {x.Lastname}".Trim(), x.Email!.Trim()))
                    .Where(x => MailAddress.TryCreate(x.Email, out var address) && address.Address == x.Email)
                    .DistinctBy(x => x.Email, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            detail.HandoffSchedule = MapHandoffSchedule(entity, detail.HandoffRecipients);
            return detail;
        }

        private static LoadHandoffScheduleDto? MapHandoffSchedule(LeaseTransitionChecklist entity, List<HandoffRecipientDto>? recipients = null)
        {
            if (entity.Phase != ELeaseTransitionPhase.MoveIn || entity.HandoffPickupAt is not DateTimeOffset pickupAt ||
                entity.HandoffTimeZone is not string zoneId || entity.HandoffLocation is not string location ||
                !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone)) return null;

            var status = GetEmailStatus(entity);
            var revision = recipients is null ? null : GetScheduleRevision(entity, recipients);
            if (status == "sent" && recipients is not null)
            {
                var sent = GetEmailedRecipientKeys(entity);
                if (recipients.Any(x => !sent.Contains(RecipientKey(x.Email)))) status = "notSent";
            }

            return new(
                TimeZoneInfo.ConvertTime(pickupAt, zone).ToString(PickupTimeFormat, CultureInfo.InvariantCulture),
                zoneId, pickupAt.ToUniversalTime(), location, entity.HandoffInstructions, status, revision);
        }

        private static string GetEmailStatus(LeaseTransitionChecklist entity)
        {
            if (entity.HandoffEmailStatus == "sending" && entity.HandoffEmailClaimedAt <= DateTimeOffset.UtcNow - EmailClaimDuration)
                return "needsReview";
            return entity.HandoffEmailStatus ?? "notSent";
        }

        private static string GetScheduleRevision(LeaseTransitionChecklist entity, List<HandoffRecipientDto> recipients) =>
            Hash(JsonSerializer.Serialize(new
            {
                entity.HandoffPickupAt,
                entity.HandoffTimeZone,
                entity.HandoffLocation,
                entity.HandoffInstructions,
                Recipients = recipients.Select(x => RecipientKey(x.Email)).Order(StringComparer.Ordinal)
            }));

        private static string RecipientKey(string email) => Hash(email.ToUpperInvariant());

        private static HashSet<string> GetEmailedRecipientKeys(LeaseTransitionChecklist entity) =>
            (entity.HandoffEmailedRecipients ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        private static (string Html, string Text) BuildHandoffEmail(LoadLeaseTransitionChecklistDto detail, LoadHandoffScheduleDto schedule)
        {
            var rental = string.Join(" · ", new[] { detail.PropertyName, detail.UnitName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var localTime = DateTime.ParseExact(schedule.PickupLocalDateTime, PickupTimeFormat, CultureInfo.InvariantCulture);
            var pickup = $"{localTime.ToString("dddd, MMMM d, yyyy 'at' h:mm tt", CultureInfo.InvariantCulture)} ({schedule.TimeZone})";
            var body = new List<string> { $"Your move-in key pickup for {rental} is scheduled for {pickup}.", $"Pickup location: {schedule.Location}" };
            if (!string.IsNullOrWhiteSpace(schedule.Instructions)) body.Add($"Instructions: {schedule.Instructions}");
            var content = PropertyPeaceEmailLayout.Heading("Your move-in key pickup") +
                string.Concat(body.Select(line => PropertyPeaceEmailLayout.Paragraph(WebUtility.HtmlEncode(line).ReplaceLineEndings("<br>"))));
            return (PropertyPeaceEmailLayout.Render(content), string.Join("\n\n", body));
        }
    }
}
