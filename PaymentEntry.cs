using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;

namespace Kesco.App.Web.Docs.Payments;

/// <summary>Однократные параметры запуска. Код архивной карточки читает ядро.</summary>
internal sealed record PaymentEntry(int? Source,int? Field,int? Part,int? Parent,int? Person,bool Incoming,int? BankRow)
{
    internal static (PaymentEntry Input,string Address) Parse(Uri uri)
    {
        var query=QueryHelpers.ParseQuery(uri.Query);
        string? Read(string key)
        {
            if(!query.TryGetValue(key,out var values))return null;
            if(values.Count!=1)throw new FormatException("Повтор параметра "+key);
            return values[0];
        }
        int? Number(string key)
        {
            if(Read(key) is not string value)return null;
            if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id) ||
               id==0 && key is not ("part" or "Id") || key=="part" && id>11)throw new FormatException("Проверьте параметр "+key);
            return id;
        }
        var doc=Number("docid");
        var other=Number("sourceDocID");
        var id=Number("Id");
        if(id==0)id=null;
        var part=Number("part");
        var field=Number("fieldId");
        var parent=Number("parentid");
        var bank=Number("bcid");
        var dir=Read("docdir")?.ToLowerInvariant();
        var source=other??doc;
        if(doc!=null && other!=null && doc!=other || dir is not (null or "out" or "in") ||
           source==null && (field!=null || part!=null) || id!=null && source!=null && (field==null || part!=null) ||
           new[]{source,parent,bank}.Count(x=>x!=null)>1 || id!=null && (parent!=null || bank!=null) ||
           Read("bcrow")!=null)throw new FormatException("Несовместимые параметры открытия платежа.");
        foreach(var key in new[]{"noSign","fromBase","readonly","prn"})_=Read(key);
        var input=new PaymentEntry(source,field,part,parent,Number("currentperson"),dir=="in",bank);
        foreach(var key in new[]{"docid","sourceDocID","fieldId","part","parentid","currentperson","bcid","docdir"})
            query.Remove(key);
        return (input,QueryHelpers.AddQueryString(uri.GetLeftPart(UriPartial.Path),query));
    }
}
