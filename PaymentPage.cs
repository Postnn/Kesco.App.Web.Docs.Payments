using Clayzor.Lib.Entities.Documents.Payments;
using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.DBSelect.Documents;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Docs.Payments;

internal interface IPaymentInput
{
    Task DuringSelectionAsync(Func<Task> action,ClayDocumentEvents events);
    string? PendingText(string key);
}

internal sealed class PaymentPage<T>(DocumentSession<T> session,IDocumentActor actor,IDocumentStore<T> store,PaymentDates dates)
    : DocumentPage<T>(session,actor,store),IPaymentInput where T:Payment
{
    /// <inheritdoc/>
    public override async Task HeaderAsync(ClayDocumentHeader header,CancellationToken ct)
    {
        var before=Session.Input.Header.Date;
        await base.HeaderAsync(header,ct);
        if(before!=header.Date)dates.Remember(Session.Source.Actor,false,header.Date);
    }

    internal string? Hint {get;set;}
    internal int? PreviousAgreement {get;set;}
    internal string? ExchangeStatus {get;set;}
    internal PaymentOrigin Origin {get;init;}=new();
    private int selections;
    protected override bool Working=>selections!=0;
    string? IPaymentInput.PendingText(string key)=>Session.Raw.GetValueOrDefault(key);
    async Task IPaymentInput.DuringSelectionAsync(Func<Task> action,ClayDocumentEvents events)
    {
        selections++;
        try
        {
            var task=action();
            if(!task.IsCompleted && !events.Lifetime.IsCancellationRequested)await events.Changed();
            await task;
        }
        finally
        {
            selections--;
            if(!events.Lifetime.IsCancellationRequested && !Session.Revoked)await events.Changed();
        }
    }
    protected override string Field(string path)=>path switch
    {
        "1" or "458" or "774"=>"Payer",
        "2" or "459" or "775"=>"Recipient",
        "3" or "460" or "776"=>"PayerAccount",
        "4" or "461" or "782"=>"RecipientAccount",
        "23" or "462" or "777"=>"Amount",
        "22" or "493" or "778"=>"Purpose",
        "7" or "908"=>"Received",
        "578" or "675"=>"Paid",
        "1437" or "1438" or "1439"=>"vat",
        _=>path
    };
}
