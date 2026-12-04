using brownstone_hub_api.Dtos.AICopilot;
using brownstone_hub_api.Services.WrenActions;
using Xunit;

namespace brownstone_hub_api.Tests.Services.WrenActions;

public sealed class WrenVoiceReplyTests
{
    [Fact]
    public void PreservesAmountsDatesAndFollowUp()
    {
        var response = new WrenChatResponseDto
        {
            Content = "One lease expires on June 30. The balance due is $1,250.75.",
            FollowUpQuestion = "Would you like the payment history?"
        };

        Assert.Equal("One lease expires on June 30. The balance due is $1,250.75. Would you like the payment history?",
            WrenVoiceReply.Build(response, []));
    }

    [Fact]
    public void SpeaksOnlyTheWrittenReplyAndNotTheVisualOverview()
    {
        var response = new WrenChatResponseDto
        {
            Content = "I've put the details in the chat.",
            Metrics = [new() { Label = "Total overdue", Value = "1250.75", Money = true }],
            Items = [new() { Title = "Property", Detail = "Shannon House" }]
        };

        Assert.Equal("I've put the details in the chat.",
            WrenVoiceReply.Build(response, ["Shannon House"], ["Shannon House"]));
        Assert.Equal("I've put the details in the chat.", response.Content);
        Assert.Equal("Shannon House", response.Items[0].Detail);
    }

    [Fact]
    public void KeepsSafeSentencesWhenAnotherSentenceIncludesPrivateData()
    {
        var response = new WrenChatResponseDto
        {
            Content = "This request is for Shannon House, see the details below. Sam Example reported it. The repair is in progress.",
            FollowUpQuestion = "Would you like the repair history?",
            Items = [new() { Title = "Property", Detail = "Shannon House" }]
        };

        Assert.Equal("This request is for Shannon House, see the details below. The repair is in progress. Would you like the repair history?",
            WrenVoiceReply.Build(response, ["Sam Example", "Shannon House"], ["Shannon House"]));
    }

    [Fact]
    public void SkipsPrivateContactsEvenWhenApprovedForVisualDisplay()
    {
        var response = new WrenChatResponseDto
        {
            Content = "Sam Example can be reached at sam@example.test.",
            FollowUpQuestion = "Would you like Sam Example's number?",
            Items = [new() { Title = "Sam Example", Value = "sam@example.test" }],
            Sources = [new() { Kind = "tenant-contacts" }]
        };

        Assert.Equal("I found a matching tenant. Tenant contact information is private.",
            WrenVoiceReply.Build(response, ["Sam Example"], ["Sam Example", "sam@example.test"]));
        response.Sources.Clear();
        Assert.Equal("I couldn't give a reliable spoken answer to that.", WrenVoiceReply.Build(response, ["Sam Example"]));
    }

    [Fact]
    public void SpeaksTheProposedChangeAndAsksForConfirmationWhilePending()
    {
        var response = new WrenChatResponseDto
        {
            Content = "I’ve prepared the vendor assignment. Review the details in the chat.",
            Items = [new() { Title = "Vendor", Detail = "Oak Plumbing" }],
            PendingConfirmation = new() { Status = "pending", Prompt = "Internal confirmation metadata." }
        };

        Assert.Equal("I’ve prepared the vendor assignment. Review the details in the chat. Say confirm the change to apply it.",
            WrenVoiceReply.Build(response, []));

        response.PendingConfirmation.Status = "completed";
        Assert.DoesNotContain("Say confirm the change", WrenVoiceReply.Build(response, []));
    }

    [Fact]
    public void ReadsTheTenantMessagePreviewBeforeAskingToSend()
    {
        var response = new WrenChatResponseDto
        {
            Content = "To Casey Example by SMS. The plumber is running late.",
            PendingConfirmation = new() { Status = "pending", Prompt = "Send it?" }
        };

        Assert.Equal("To Casey Example by SMS. The plumber is running late. Send it?",
            WrenVoiceReply.Build(response, ["Casey Example"], ["Casey Example"]));

        response.Content += " " + new string('x', 900);
        Assert.Equal("Review the full message, recipient, and channel in the chat before deciding whether to send it.",
            WrenVoiceReply.Build(response, ["Casey Example"], ["Casey Example"]));
    }

    [Fact]
    public void KeepsTheLeadingAnswerAndTheFollowUpInALongResponse()
    {
        var response = new WrenChatResponseDto
        {
            Content = "The roof repair is complete. " + string.Join(" ", Enumerable.Repeat(
                "A complete maintenance summary lists each visit, the supplies involved, the work performed, and the outcome of the inspection.", 24)),
            FollowUpQuestion = "Would you like to hear what was repaired?"
        };

        var answer = WrenVoiceReply.Build(response, []);

        Assert.StartsWith("The roof repair is complete.", answer);
        Assert.EndsWith(response.FollowUpQuestion, answer);
        Assert.True(answer.Length < response.Content.Length);
    }

    [Fact]
    public void IgnoresLinksOpaqueReferencesAndPrivateFieldsInTheVisualResponse()
    {
        var response = new WrenChatResponseDto
        {
            Content = "The leak has been repaired. Reference 624e49ac-f3f3-4850-8c6c-f3fc0a75217e. [Read the full record](https://example.test/report)",
            Items = [new() { Title = "Reported by", Detail = "Sam Example", Value = "sam@example.test" }],
            ActivityStatus = "Internal activity metadata"
        };

        var answer = WrenVoiceReply.Build(response, ["Sam Example"], ["sam@example.test"]);

        Assert.StartsWith("The leak has been repaired.", answer);
        Assert.DoesNotContain("624e49ac", answer);
        Assert.DoesNotContain("example.test", answer);
        Assert.DoesNotContain("Sam Example", answer);
        Assert.DoesNotContain("metadata", answer);
    }

    [Fact]
    public void DoesNotReadCardsWhenTheConversationalReplyIsEmpty()
    {
        var response = new WrenChatResponseDto
        {
            Metrics = [new() { Label = "Current rent due", Value = "$1,200", Money = true }],
            Items = [new() { Title = "Loose front door knob", Detail = "Assigned" }]
        };

        Assert.Equal("I couldn't give a reliable spoken answer to that.", WrenVoiceReply.Build(response, []));
    }
}
