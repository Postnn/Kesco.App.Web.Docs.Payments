using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.Payments;
using Clayzor.Lib.Entities.Documents.Payments.Bank;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.DBSelect.Documents;
using Microsoft.AspNetCore.WebUtilities;

namespace Kesco.App.Web.Docs.Payments;

internal sealed class Reader<T>(DocumentDefinition<T> definition,DocumentSources sources,IDocumentActor actor,
    ISzDirectory directory,PaymentImport import,IDocumentMessages messages,IBankJournal bank,PaymentBases bases,IConfiguration config,BankDraft draft,PaymentDates dates) where T:Payment
{
    internal async Task<DocumentPage<T>> Open(DocumentEntry entry,PaymentEntry? input,Uri? address,CancellationToken ct,PaymentOrigin? evidence=null)
    {
        var origin=evidence??new PaymentOrigin();
        var store=PaymentStore.Create(sources,definition,origin,config.GetValue<bool>("Payments:VerifiedArchive"));
        var user=await actor.CurrentAsync(ct);
        var source=await store.ReadAsync(entry.Id,ct);
        source.Require(definition.Map.Type,entry.Id,user.Id);
        var args=QueryHelpers.ParseQuery(address?.Query??"");
        var view=args.TryGetValue("readonly",out var flag) && flag.ToString().ToLowerInvariant() is "1" or "yes";
        var proposed=source.Content.Header;
        if(!source.HasForm && source.Editable && !entry.Print && !view)
        {
            var header=source.Content.Header;
            if(source.Id==0 && !source.Type.AutoDate)
                header=header with {Date=dates.Read(user.Id,false,header.Date)};
            var date=source.Id==0?dates.Read(user.Id,true,header.Date):header.Date;
            Payment initial=source.Content.Body switch
            {
                PaymentOrder order=>order with {Paid=date,Received=date,Currency=183,Rate=1},
                SwiftTransfer swift=>swift with {Paid=date,Received=date,Rate=1},
                MemorialOrder memorial=>memorial with {Rate=1},
                _=>throw new FormatException()
            };
            proposed=header;
            source=source with {Content=source.Content with {Body=(T)initial}};
        }
        var session=new DocumentSession<T>(definition,store,source,entry.Id,user.Id,entry.Print)
        {
            ConfirmWriteAsync=(from,data,dialog,token)=>origin.ConfirmAsync(bank,from,data,dialog,token),
            ViewOnly=view,SuppressSignatures=args.ContainsKey("fromBase") || args.TryGetValue("noSign",out var ns) && ns!="0"
        };
        var page=new PaymentPage<T>(session,actor,store,dates)
        {
            Origin=origin,
            PositionSelection=source.HasForm && !entry.Print && address!=null?PositionReturn.Open(address):null
        };
        if(source.HasForm && !entry.Print)
        {
            try
            {
                var entries=await bank.Details(null,source.Id,null,ct);
                page.ExchangeStatus=string.Join(" · ",entries.Select(x=>$"БК № {x.Client}"+
                    (x.Exported!=null?" · выгружен":"")+(x.Imported!=null?" · загружен":"")));
            }
            catch(Exception) when(!ct.IsCancellationRequested){page.ExchangeStatus="Не удалось проверить обмен с БК.";}
        }
        if(input==null || entry.Print || !session.Editable)return page;
        var data=session.Input with {Header=proposed};
        if(input.Parent is int parent)
        {
            if(entry.Id!=0)throw new FormatException("Копирование доступно для новой карточки.");
            var from=await store.ReadAsync(parent,ct);
            from.Require(definition.Map.Type,parent,user.Id);
            if(!from.HasForm)throw new FormatException("Нет электронной формы для копирования.");
            var val=from.Content.Body with {Amount=null,Rate=1,Tax=null,VatCode=null};
            if(val is DatedPayment x)val=(T)(Payment)(x with {Paid=data.Header.Date,Received=data.Header.Date});
            if(val is SwiftTransfer fx)val=(T)(Payment)(fx with {Credit=null,LossBearer=null});
            if(val is PaymentOrder order)val=(T)(Payment)(order with {Kbk="",Period="",Okato=""});
            var links=data.Links;
            foreach(var l in from.Content.Links.DeclaredBases.Where(l=>l.FieldId is 451 or 452 or 463 or 490 or 783 or 786))
                links=links.Set(l.FieldId!.Value,new BasisChoice(l.BasisId,l.BasisType));
            data=data with {Body=val,Header=data.Header with {Description=from.Content.Header.Description},Links=links};
        }
        if(input.Source!=null || input.BankRow!=null)
        {
            var proposal=await import.Fill(definition,source,data,input,origin,ct);
            ct.ThrowIfCancellationRequested();
            data=proposal.Data;
            proposal.Accept();
            page.Hint=source.HasForm?"Предложена привязка. Проверьте основание и сохраните документ или отмените изменение.":
                "Данные перенесены в черновик. Проверьте реквизиты перед сохранением.";
        }
        if(!source.HasForm && input.Person is int person && (input.Incoming?data.Body.Recipient:data.Body.Payer)==null)
        {
            var choice=(await directory.Find(new("payment-party",PaymentRules.Day(data.Body,data.Header.Date)),"",person,ct)).Single();
            data=data with {Body=(T)PaymentParties.Person(data.Body,!input.Incoming,choice)};
        }
        if(input.BankRow!=null && data.Body.PayerFor!=null)
            page.PreviousAgreement=await draft.Previous(data.Body,definition.Map.Type,data.Header.Date,ct);
        session.Change(data);
        return page;
    }

    internal async Task<object> Print(DocumentEntry entry,CancellationToken ct)
    {
        DocumentPage<T> page;
        try { page=await Open(entry,null,null,ct); }
        catch(DocumentRuleException error) when(error.Revokes(entry.Id))
        {
            // Не раскрываем, существует ли карточка другого типа или недоступного владельца.
            throw new FormatException("Электронная форма недоступна.");
        }
        var model=page.Session.Input;
        if(entry.Id<=0 || !page.Session.Source.HasForm)throw new FormatException("Электронная форма недоступна.");
        var labels=await bases.Captions(model.Links,ct);
        var day=PaymentRules.Day(model.Body,model.Header.Date);
        async Task<Choice?> Account(int? party,int? account)
        {
            if(model.Body is PaymentOrder || account==null)return null;
            return (await directory.Find(new("payment-account",day,party,model.Body.Currency,Kind:definition.Map.Type),
                "",account,ct)).SingleOrDefault()??throw new DocumentRuleException("Банк платежа недоступен для печати.");
        }
        var payer=await Account(model.Body.Payer,model.Body.PayerAccount);
        var recipient=await Account(model.Body.Recipient,model.Body.RecipientAccount);
        var resources=(await directory.Find(new("currency",day),"",model.Body.Currency,ct)).SingleOrDefault();
        var rows=new Dictionary<(string,int),string>();
        var contract=model.Links.DeclaredBases.FirstOrDefault(x=>x.FieldId is 451 or 463)?.BasisId;
        foreach(var section in model.Sections.Items)
        foreach(var row in model.Sections.Get<Allocation>(section.Key).Rows)
        {
            var filter=section.Key=="vat"?new SzFilter("vat",day,model.Body.Payer,Other:model.Body.Recipient):
                new SzFilter("budget",day,contract);
            var choice=(await directory.Find(filter,"",row.Data.Item,ct)).SingleOrDefault();
            rows[(section.Key,row.Data.Item)]=choice?.Title??"№ "+row.Data.Item;
        }
        var history=entry.Messages?await messages.ReadAsync(entry.Id,ct):[];
        return new {View=page.View,Body=(Payment)model.Body,Labels=labels,PayerBank=payer,RecipientBank=recipient,Resource=resources?.Title,Rows=rows,model.Header,model.Sections,model.Links,Zone=entry.ClientZone,
            Messages=history.Select(x=>new ClayPrintedMessage(x.Отправитель,x.Получатели,x.Сообщение,x.Отправлено)).ToArray()};
    }
}
