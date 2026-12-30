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
    internal PositionReturn? PositionSelection {get;init;}
    private int selections;
    protected override bool Working=>selections!=0 || PositionSelection?.Sending==true;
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
    /// <inheritdoc/>
    protected override string Field(string path)=>path switch
    {
        "1" or "458" or "774"=>"Payer",
        "2" or "459" or "775"=>"Recipient",
        "3" or "460" or "776"=>"PayerAccount",
        "4" or "461" or "782"=>"RecipientAccount",
        "5" or "491" or "787"=>"Currency",
        "8" or "1451" or "1455"=>"PayerName",
        "9" or "1452" or "1456"=>"RecipientName",
        "10" or "1792" or "1794"=>"PayerInn",
        "11"=>"PayerBic",
        "12" or "1453" or "1457"=>"PayerNumber",
        "13"=>"PayerClearing",
        "14"=>"PayerBankName",
        "15" or "1793" or "1795"=>"RecipientInn",
        "16"=>"RecipientBic",
        "17" or "1454" or "1458"=>"RecipientNumber",
        "18"=>"RecipientClearing",
        "19"=>"RecipientBankName",
        "24"=>"PayerKpp",
        "25"=>"RecipientKpp",
        "26"=>"PayerBranch",
        "27"=>"RecipientBranch",
        "755"=>"Kbk",
        "757"=>"Period",
        "909"=>"Credit",
        "1480"=>"LossBearer",
        "23" or "462" or "777"=>"Amount",
        "22" or "493" or "778"=>"Purpose",
        "7" or "908"=>"Received",
        "578" or "675"=>"Paid",
        "1437" or "1438" or "1439"=>"vat",
        _=>path
    };
}
