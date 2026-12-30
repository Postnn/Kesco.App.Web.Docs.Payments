using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.SZ;
using Clayzor.Lib.Entities.Documents.Payments;
using Clayzor.Lib.Entities.Documents.Payments.Bank;

namespace Kesco.App.Web.Docs.Payments;

/// <summary>Формирует единое предложение заполнения. Команд записи не вызывает.</summary>
internal sealed class PaymentImport(MemoReader reader,ISzDirectory directory,TaxSettings taxes,BankDraft bank,PaymentBases bases)
{
    internal async Task<(DocumentContent<T> Data,Action Accept)> Fill<T>(DocumentDefinition<T> definition,DocumentSnapshot<T> source,
        DocumentContent<T> input,PaymentEntry entry,PaymentOrigin origin,CancellationToken ct) where T:Payment
    {
        if(entry.BankRow is int record)return (await bank.Load(source,input,record,origin,ct),()=>{});
        var kind=await bases.SourceType(entry.Source!.Value,ct);
        if(kind is not (2294 or 2327 or 2295 or 2328 or 2329))
        {
            if(entry.Part!=null || source.HasForm)throw new DocumentRuleException("Ожидается создание по основанию.");
            return (await bases.Add(definition,input,entry.Source.Value,entry.Field,ct),()=>{});
        }
        var from=await reader.Read(entry.Source!.Value,definition.Map.Type,entry.Field,source.Id,ct);
        var part=from.SelectPart(entry.Part,taxes.Periods);
        var previous=input.Links.DeclaredBases.Where(x=>x.FieldId==from.Field).ToArray();
        if(previous.Any(x=>x.BasisId==from.Id))throw new DocumentRuleException("Эта СЗ уже привязана.");
        var links=input.Links.Set(from.Field,[..previous.Select(x=>new BasisChoice(x.BasisId,x.BasisType)),new(from.Id,from.Kind)]);
        if(source.HasForm)return (input with {Links=links},()=>origin.Remember(from,null,null));
        var memo=from.Memo;
        var day=PaymentRules.Day(input.Body,input.Header.Date);
        var currency=memo is CurrencyTransfer fx?fx.PaymentCurrency:183;
        var (mode,rate)=memo switch { Domestic d=>(d.Mode,d.Rate),Correspondent c=>(c.Mode,c.Rate),_=>((int?)null,(decimal?)null) };
        async Task<decimal> Convert(decimal gross,bool budget=false)
        {
            if(memo is not (Domestic or Correspondent) || memo.Currency==183)return gross;
            var rule=budget && memo is Correspondent?0:mode??0;
            if(!budget && rule!=2 && rate.HasValue && gross>0)gross+=gross*rate.Value/100m;
            var conversion=await SzRules.ConvertAsync(gross,memo.Currency??0,rule,rule==2?rate:null,day,directory,ct);
            return conversion.Total;
        }
        var amount=await Convert(part?.Amount??memo.Amount??throw new DocumentRuleException("Нет суммы основания."));
        if(amount<=0 || currency is not >0)throw new DocumentRuleException("Нет суммы или валюты основания.");
        var body=(Payment)input.Body;
        async Task<Choice> Require(SzFilter filter,int? id)
        {
            if(id is not >0)throw new DocumentRuleException("Неполные реквизиты СЗ.");
            return (await directory.Find(filter,"",id,ct)).SingleOrDefault()??
                throw new DocumentRuleException("Недоступны реквизиты СЗ на дату платежа.");
        }
        var payer=await Require(new("payment-party",day),memo.Payer);
        var recipient=await Require(new("payment-party",day),memo.Recipient);
        if(previous.Length==0)
        {
            body=PaymentParties.Person(PaymentParties.Person(body,true,payer),false,recipient);
            var account=await Require(new("payment-account",day,memo.Recipient,currency,Kind:source.Type.Code),memo.Account);
            body=PaymentParties.Account(body,false,account);
            if(memo is Correspondent correspondent && body is PaymentOrder domestic)
            {
                var intermediary=await Require(new SzFilter("payment-account",day,account.Bank,183,Kind:2066),
                    correspondent.CorrespondentAccount);
                if(intermediary.Country!=188 || string.IsNullOrWhiteSpace(intermediary.Bic) ||
                   string.IsNullOrWhiteSpace(intermediary.Number))
                    throw new DocumentRuleException("Не подтверждены реквизиты рублёвого корреспондента.");
                // Склад получателя остаётся первым звеном. Счёт его банка и БИК российского корреспондента — вторым.
                body=domestic with {RecipientClearing=intermediary.Number,RecipientBic=intermediary.Bic,
                    RecipientBranch=intermediary.Name??""};
            }
            body=body with {Currency=currency,PayerFor=(memo as Commercial)?.PayerFor??memo.Payer,
                RecipientFor=(memo as Commercial)?.RecipientFor??memo.Recipient,Purpose=memo.Purpose};
        }
        else if(body.Payer!=memo.Payer || body.Recipient!=memo.Recipient || currency!=body.Currency)
            throw new DocumentRuleException("Проверьте валюту и стороны выбранных записок.");
        else body=body with {Purpose=body.Purpose+" "+memo.Purpose};
        if(body is PaymentOrder order && memo is Fiscal fiscal)
        {
            var kbk=part==null?((TaxPayment)fiscal).Kbk:taxes.Code(part.Part);
            if(string.IsNullOrWhiteSpace(kbk))throw new DocumentRuleException("Для этой части не задан действующий КБК.");
            body=order with {Kbk=kbk,Period=fiscal.Period,Okato=fiscal.Okato,
                Purpose=part==null?memo.Purpose:$"Оплата {part.Caption} за {fiscal.Period}"};
        }
        body=PaymentRules.Debit(body,amount+(previous.Length==0?0:body.Amount??0));
        var lines=input.Sections.Get<Allocation>("vat");
        var budget=input.Sections.Get<Allocation>("budget");
        if(memo is Domestic or Correspondent)
        {
            foreach(var row in from.Sections.Get<Allocation>("vat").Rows)
            {
                var tax=row.Data.Tax;
                var gross=await Convert(row.Data.Amount);
                if(memo.Currency!=183)
                    tax=SzRules.Included(gross,(await Require(new("vat",day,payer.Id,Other:recipient.Id),row.Data.Item)).Fraction);
                var existing=lines.Rows.SingleOrDefault(x=>x.Data.Item==row.Data.Item);
                if(existing==null)lines=lines.Add(new(row.Data.Item,gross,tax??0));
                else
                {
                    var vatRate=await Require(new("vat",day,payer.Id,Other:recipient.Id),row.Data.Item);
                    lines=lines.Update(existing.LocalId,PaymentRules.MergeVat(existing.Data,gross,vatRate.Fraction));
                }
            }
        }
        else
        {
            int item=memo is Fiscal?1:2;
            var existing=lines.Rows.SingleOrDefault(x=>x.Data.Item==item);
            lines=existing==null?lines.Add(new(item,amount,0)):lines.Update(existing.LocalId,new(item,existing.Data.Amount+amount,0));
        }
        if(previous.Length==0 && memo is Commercial)
        {
            foreach(var row in from.Sections.Get<Allocation>("budget").Rows)
                budget=budget.Add(new(row.Data.Item,await Convert(row.Data.Amount,true)));
            foreach(var link in from.Links.DeclaredBases)
            {
                var target=definition.Bases.SingleOrDefault(x=>x.AllowedTypes.Contains(link.BasisType));
                if(target==null)continue;
                var old=links.DeclaredBases.Where(x=>x.FieldId==target.FieldId);
                links=links.Set(target.FieldId,[..old.Select(x=>new BasisChoice(x.BasisId,x.BasisType)),new(link.BasisId,link.BasisType)]);
            }
        }
        var header=previous.Length==0?input.Header with {Description=from.Header.Description}:input.Header;
        var result=input with {Header=header,Body=(T)(body with {Tax=lines.Rows.Sum(x=>x.Data.Tax??0),
            VatCode=lines.Rows.Length==1?lines.Rows[0].Data.Item:null}),Links=links,Sections=input.Sections.With(lines).With(budget)};
        if(result.Links.DeclaredBases.Any(x=>x.FieldId is 451 or 463 or 783 or 452 or 490 or 786))
            result=await bases.Recalculate(result,ct);
        return (result,()=>origin.Remember(from,part,result.Body as PaymentOrder));
    }
}
