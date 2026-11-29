using System.Security.Claims;
using System.Text.RegularExpressions;
using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using brownstone_hub_api.Controllers;
using brownstone_hub_api.Data;
using brownstone_hub_api.Dtos.Application;
using brownstone_hub_api.Dtos.Lease;
using brownstone_hub_api.Dtos.Leads;
using brownstone_hub_api.Dtos.Tenant;
using brownstone_hub_api.Dtos.TenantDocument;
using brownstone_hub_api.Dtos.User;
using brownstone_hub_api.Enums;
using brownstone_hub_api.Models;
using brownstone_hub_api.Repositories.ApplicationInvites;
using brownstone_hub_api.Repositories.Applications;
using brownstone_hub_api.Repositories.LeaseInstances;
using brownstone_hub_api.Repositories.Leases;
using brownstone_hub_api.Repositories.Listings;
using brownstone_hub_api.Repositories.Properties;
using brownstone_hub_api.Repositories.TenantDocuments;
using brownstone_hub_api.Repositories.Tenants;
using brownstone_hub_api.Repositories.Units;
using brownstone_hub_api.Repositories.Users;
using brownstone_hub_api.Services.ApplicationInviteService;
using brownstone_hub_api.Services.ApplicationPdfService;
using brownstone_hub_api.Services.ApplicationService;
using brownstone_hub_api.Services.AzureBlobService;
using brownstone_hub_api.Services.BackgroundCheckService;
using brownstone_hub_api.Services.EmailService;
using brownstone_hub_api.Services.ESignatureService;
using brownstone_hub_api.Services.Leads;
using brownstone_hub_api.Services.LeaseService;
using brownstone_hub_api.Services.NotificationService;
using brownstone_hub_api.Services.TenantDocumentService;
using brownstone_hub_api.Services.TenantService;
using brownstone_hub_api.Services.Timelines;
using brownstone_hub_api.Services.UnitService;
using brownstone_hub_api.Services.UserService;
using brownstone_hub_api.Tests.Helpers;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace brownstone_hub_api.Tests.Services.Leads;

public sealed class LeadToTenantWorkflowTests(ITestOutputHelper output)
{
    private const long OrganizationId = 1;
    private const long LandlordId = 99;
    private const long ListingId = 10;
    private const long PropertyId = 20;
    private const long UnitId = 30;
    private const string ApplicantEmail = "avery.workflow@example.test";
    private static readonly byte[] TestPdf = "%PDF-1.4\nSynthetic signed agreement fixture\n%%EOF\n"u8.ToArray();

    [Fact]
    public async Task Listing_inquiry_becomes_a_tenant_only_after_recording_the_signed_agreement()
    {
        await using var db = DbContextFactory.Create();
        await SeedListingAsync(db);
        var mapper = MapperFactory.Create();
        var staff = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, LandlordId.ToString()),
                new Claim(ClaimTypes.Role, "Landlord")], "workflow-test"))
        };
        staff.Items["OrganizationId"] = OrganizationId;
        staff.Items["UserId"] = LandlordId;
        var http = new HttpContextAccessor { HttpContext = staff };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FrontendBaseUrl"] = "https://app.example.invalid"
        }).Build();

        var files = new LocalBlobStorage();
        var azure = new Mock<IAzureBlobService>(MockBehavior.Strict);
        azure.Setup(x => x.GenerateBlobSasUri(files.Client, It.IsAny<BlobClient>(), It.IsAny<TimeSpan>()))
            .Returns((BlobServiceClient _, BlobClient blob, TimeSpan _) => blob.Uri.ToString());
        var pdfs = new Mock<IApplicationPdfService>(MockBehavior.Strict);
        pdfs.Setup(x => x.GenerateApplicationPdfAsync(It.IsAny<RentalApplication>())).ReturnsAsync(TestPdf);
        pdfs.Setup(x => x.SaveApplicationPdfToBlobAsync(TestPdf, It.IsAny<long>(), It.IsAny<string>()))
            .ReturnsAsync("application.pdf");
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetCurrentUser()).ReturnsAsync(new LoadUserDto { Id = LandlordId, Roles = ["Landlord"] });
        var invitationsSent = new List<string>();
        var email = new Mock<IEmailService>(MockBehavior.Strict);
        email.Setup(x => x.SendEmailAsync(ApplicantEmail, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, string _, string plainText, CancellationToken _) => invitationsSent.Add(plainText))
            .ReturnsAsync(true);
        var notifications = Mock.Of<INotificationService>();
        var properties = new PropertyRepository(db, NullLogger<PropertyRepository>.Instance, mapper);
        var applications = new ApplicationRepository(db, mapper, NullLogger<ApplicationRepository>.Instance);
        var inviteRepository = new ApplicationInviteRepository(db, mapper, NullLogger<ApplicationInviteRepository>.Instance);
        var invites = new ApplicationInviteService(inviteRepository, properties, users.Object, applications,
            pdfs.Object, files.Client, azure.Object, configuration, email.Object, notifications, http,
            Mock.Of<IWebHostEnvironment>(), NullLogger<ApplicationInviteService>.Instance, db);
        var tokenDelivery = new FakeLeadTokenDelivery();
        var leads = new LeadService(db, new PermitAllLeadAbuseGuard(), TimeProvider.System, tokenDelivery, applicationInvites: invites);
        var publicLeads = Bind(new PublicLeadController(leads, new PublicLeadSessionService(
            new EphemeralDataProtectionProvider(), TimeProvider.System)), new DefaultHttpContext());
        var staffLeads = Bind(new LeadController(leads), staff);
        var inviteController = new ApplicationInviteController(invites);

        var inquiry = await publicLeads.Inquiry(ListingId, new PublicInquiryRequest(
            "Avery Workflow", ApplicantEmail, null, LeadSourceKind.ListingWebsite, "workflow-inquiry", new()), default);
        Assert.IsType<PublicInquiryResult>(Assert.IsType<AcceptedResult>(inquiry).Value).Receipt.Should().NotBeNullOrWhiteSpace();
        var inbox = await ReadLeadInboxAsync(staffLeads);
        var lead = inbox.Items.Should().ContainSingle().Which;
        lead.Email.Should().Be(ApplicantEmail);
        lead.Status.Should().Be(LeadStatus.New);
        var verificationCode = tokenDelivery.TokenFor(lead.Id, LeadTokenPurpose.ContactVerification);
        Read<PublicVerificationResult>(await publicLeads.Verify(ListingId, new(verificationCode), default))
            .Session.Should().NotBeNullOrWhiteSpace();
        Read<LeadDetail>(await staffLeads.Detail(lead.Id, default)).ContactVerified.Should().BeTrue();
        output.WriteLine($"Listing #{ListingId}: inquiry entered the lead inbox as lead #{lead.Id} and contact was verified.");

        var pending = Read<ApplicationLinkDto>(await staffLeads.InviteToApply(lead.Id, default));
        pending.Status.Should().Be("pending");
        pending.InvitationDelivered.Should().BeTrue();
        Read<ApplicationLinkDto>(await staffLeads.InviteToApply(lead.Id, default)).ApplicationId.Should().Be(pending.ApplicationId);
        var applicationToken = Regex.Match(invitationsSent.Should().ContainSingle().Which, @"/apply/([^\s/]+)").Groups[1].Value;
        applicationToken.Should().NotBeNullOrWhiteSpace();
        (await ReadLeadInboxAsync(staffLeads)).Items.Should().ContainSingle(item => item.Status == LeadStatus.InvitedToApply);
        output.WriteLine($"Invite to Apply produced one captured email and one pending application #{pending.ApplicationId}.");

        var submitted = ReadData<LoadRentalApplicationDto>(await inviteController.SubmitApplicationWithToken(applicationToken, new()
        {
            Email = ApplicantEmail, FirstName = "Avery", LastName = "Workflow", NumberOfOccupants = 1
        }));
        submitted.Id.Should().Be(pending.ApplicationId);
        submitted.Status.Should().Be(EApplicationStatus.Submitted);
        (await ReadLeadInboxAsync(staffLeads)).Items.Should().ContainSingle(item => item.Status == LeadStatus.Applied);
        (await db.RentalApplications.CountAsync()).Should().Be(1);
        output.WriteLine($"The email link submitted that same application #{submitted.Id}, and lead #{lead.Id} moved to Applied.");

        var background = new Mock<IBackgroundCheckService>(MockBehavior.Strict);
        var applicationService = new ApplicationService(applications, users.Object, pdfs.Object, files.Client, azure.Object,
            notifications, http, Mock.Of<IListingRepository>(), NullLogger<ApplicationService>.Instance,
            Mock.Of<IWorkflowTimelineIntegration>(), dataContext: db);
        var applicationController = new ApplicationController(applicationService, pdfs.Object, applications, users.Object,
            files.Client, azure.Object, background.Object);
        var approved = ReadData<LoadRentalApplicationDto>(await applicationController.UpdateApplicationStatus(
            submitted.Id, new() { Status = EApplicationStatus.Approved }));
        approved.Status.Should().Be(EApplicationStatus.Approved);

        var tenantRepository = new TenantRepository(db, mapper);
        var tenantService = new TenantService(tenantRepository, Mock.Of<IUnitRepository>(), Mock.Of<IUnitService>(),
            properties, notifications, users.Object, http, NullLogger<TenantService>.Instance, db);
        var tenantController = Bind(new TenantController(tenantService, db, files.Client, azure.Object), staff);
        (await ReadTenantsAsync(tenantController)).Should().BeEmpty();

        var leaseRepository = new LeaseRepository(db, NullLogger<LeaseRepository>.Instance, mapper);
        var documentRepository = new TenantDocumentRepository(db, mapper, NullLogger<TenantDocumentRepository>.Instance);
        var documentService = new TenantDocumentService(files.Client, azure.Object, documentRepository, Mock.Of<IServiceProvider>(),
            Mock.Of<ILeaseInstanceRepository>(), http, NullLogger<TenantDocumentService>.Instance);
        var documentController = new TenantDocumentController(documentService);
        var signatureProvider = new Mock<IESignatureService>(MockBehavior.Strict);
        var leaseService = new LeaseService(leaseRepository, properties, http, NullLogger<LeaseService>.Instance, mapper,
            signatureProvider.Object, documentService, files.Client, configuration, notifications, userService: null,
            userContextService: null, dataContext: db, paymentRepository: null, paymentService: null, emailService: email.Object);
        var leaseController = Bind(new LeaseController(leaseService, signatureProvider.Object, documentService, files.Client,
            Mock.Of<IUserService>(), tenantRepository, db, azure.Object, notifications, NullLogger<LeaseController>.Instance, configuration), staff);
        var startDate = DateTime.Today.AddDays(7);
        var lease = ReadData<LoadLeaseDto>(await leaseController.AddOrUpdateLease(new()
        {
            PropertyId = PropertyId, UnitId = UnitId, ApplicationId = approved.Id, IsDrafted = true,
            StartDate = startDate, EndDate = startDate.AddYears(1), RentAmount = 1450m,
            LeaseLength = 12, RentFrequency = "Monthly", RentDueDay = 1
        }));
        lease.ApplicationSigner.Should().Be(new ApplicationLeaseSignerDto(approved.Id, "Avery Workflow", ApplicantEmail));
        (await ReadTenantsAsync(tenantController)).Should().BeEmpty();
        output.WriteLine($"Approval and creation of lease #{lease.Id} preserved the applicant link without adding a tenant.");

        using var pdfStream = new MemoryStream(TestPdf);
        var signedPdf = new FormFile(pdfStream, 0, pdfStream.Length, "files", "avery-signed-agreement.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
        var uploaded = ReadData<List<LoadTenantDocumentDto>>(await documentController.UploadLeaseDocument(
            lease.Id, [signedPdf], "Signed agreement sample", ETenantDocumentType.LeaseAgreement)).Should().ContainSingle().Which;
        (await ReadTenantsAsync(tenantController)).Should().BeEmpty();
        output.WriteLine($"Upload of signed agreement document #{uploaded.Id} left Tenants empty until confirmation.");

        var completed = ReadData<LoadLeaseDto>(await leaseController.RecordSignedAgreement(lease.Id, new(uploaded.Id), default));
        completed.IsActive.Should().BeTrue();
        completed.LeaseAgreement!.SignatureStatus.Should().Be(ESignatureStatus.Completed);
        completed.ApplicationSigner.Should().BeNull();
        files.Stored[($"signed-documents", completed.LeaseAgreement.SignedDocumentBlobName!)].Should().Equal(TestPdf);
        ReadData<LoadLeaseDto>(await leaseController.RecordSignedAgreement(lease.Id, new(uploaded.Id), default)).Id.Should().Be(lease.Id);

        db.ChangeTracker.Clear();
        var tenant = (await ReadTenantsAsync(tenantController)).Should().ContainSingle().Which;
        tenant.Email.Should().Be(ApplicantEmail);
        tenant.Firstname.Should().Be("Avery");
        tenant.Lastname.Should().Be("Workflow");
        tenant.LeaseId.Should().Be(lease.Id);
        completed.Tenants.Should().ContainSingle(person => person.Id == tenant.Id);
        var finishedApplication = await applications.GetApplicationById(approved.Id);
        finishedApplication!.Status.Should().Be(EApplicationStatus.LeaseSigned);
        finishedApplication.ConvertedToTenantId.Should().Be(tenant.Id);
        output.WriteLine($"After recording the signed agreement, the Tenants endpoint returned Avery Workflow as tenant #{tenant.Id} on lease #{lease.Id}.");
        signatureProvider.VerifyNoOtherCalls();
        background.VerifyNoOtherCalls();
    }

    private static TController Bind<TController>(TController controller, HttpContext http) where TController : ControllerBase
    {
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static T Read<T>(IActionResult result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result).Value);

    private static T ReadData<T>(IActionResult result)
    {
        var response = Read<ServiceResponse<T>>(result);
        response.Success.Should().BeTrue(response.Message);
        return response.Data!;
    }

    private static async Task<LeadPipelineResult> ReadLeadInboxAsync(LeadController controller) =>
        Read<LeadPipelineResult>(await controller.Pipeline(null, null, ListingId, null, null, null, default));

    private static async Task<List<LoadTenantDto>> ReadTenantsAsync(TenantController controller) =>
        ReadData<List<LoadTenantDto>>(await controller.GetAllTenantsByOrganizationId());

    private static async Task SeedListingAsync(DataContext db)
    {
        db.Users.Add(new User { Id = LandlordId, Email = "owner@example.test", FirstName = "Sample", LastName = "Owner", PasswordHash = [1], PasswordSalt = [1] });
        db.Organizations.Add(new Organization { Id = OrganizationId, Name = "Workflow Test", OwnerId = LandlordId, IsActive = true });
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = OrganizationId, UserId = LandlordId, Role = "Owner", IsActive = true });
        db.Properties.Add(new Property { Id = PropertyId, OrganizationId = OrganizationId, LandlordId = LandlordId, Name = "Workflow House" });
        db.Units.Add(new Unit { Id = UnitId, OrganizationId = OrganizationId, PropertyId = PropertyId, Name = "A", RentalMode = ERentalMode.LongTerm });
        db.Listings.Add(new Listing { Id = ListingId, OrganizationId = OrganizationId, PropertyId = PropertyId, UnitId = UnitId,
            CreatedBy = LandlordId, ListingNumber = "WORKFLOW-TEST", Status = EListingStatus.Active, AcceptOnlineApplications = true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    // Virtual SDK clients preserve the upload/read contract without network transport.
    private sealed class LocalBlobStorage
    {
        public Dictionary<(string Container, string Name), byte[]> Stored { get; } = new();
        public BlobServiceClient Client { get; }

        public LocalBlobStorage()
        {
            var service = new Mock<BlobServiceClient>(MockBehavior.Strict);
            service.Setup(x => x.GetBlobContainerClient(It.IsAny<string>())).Returns((string name) => Container(name));
            Client = service.Object;
        }

        private BlobContainerClient Container(string containerName)
        {
            var container = new Mock<BlobContainerClient>(MockBehavior.Strict);
            container.Setup(x => x.CreateIfNotExistsAsync(PublicAccessType.None, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Response.FromValue<BlobContainerInfo>(null!, Mock.Of<Response>()));
            container.Setup(x => x.GetBlobClient(It.IsAny<string>())).Returns((string name) => Blob(containerName, name));
            return container.Object;
        }

        private BlobClient Blob(string container, string name)
        {
            var blob = new Mock<BlobClient>(MockBehavior.Strict);
            blob.SetupGet(x => x.Uri).Returns(new Uri($"https://storage.example.invalid/{container}/{name}"));
            blob.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobHttpHeaders>(), null, null, null, null,
                    It.IsAny<StorageTransferOptions>(), It.IsAny<CancellationToken>()))
                .Returns((Stream stream, BlobHttpHeaders _, IDictionary<string, string>? _, BlobRequestConditions? _,
                    IProgress<long>? _, AccessTier? _, StorageTransferOptions _, CancellationToken token) => SaveAsync(stream, container, name, token));
            blob.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
                .Returns((Stream stream, BlobUploadOptions _, CancellationToken token) => SaveAsync(stream, container, name, token));
            blob.Setup(x => x.OpenReadAsync(0L, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new MemoryStream(Stored[(container, name)]));
            return blob.Object;
        }

        private async Task<Response<BlobContentInfo>> SaveAsync(Stream source, string container, string name, CancellationToken token)
        {
            using var destination = new MemoryStream();
            await source.CopyToAsync(destination, token);
            Stored[(container, name)] = destination.ToArray();
            return Response.FromValue<BlobContentInfo>(null!, Mock.Of<Response>());
        }
    }
}
