using Clayzor.Lib.Web.Controls.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using System.Globalization;

namespace Kesco.App.Web.Docs.Payments;

/// <summary>Один канал на документ. Возвращаемый ключ принадлежит сохранённой позиции.</summary>
internal sealed class PositionReturn(Uri owner)
{
    internal bool Sending { get; set; }
    internal bool Sent { get; private set; }
    internal bool Rejected { get; private set; }
    private (string Section,int Id,long Version)? pending;
    private string? pendingLabel;
    internal bool Allows(string section,int id,long version)=>pending==null || pending==(section,id,version);

    internal static PositionReturn? Open(Uri address)
    {
        var query=QueryHelpers.ParseQuery(address.Query);
        if(!query.TryGetValue("return",out var mode) || mode.ToString() is "" or "0")return null;
        if(mode.Count!=1 || mode.ToString() is not ("1" or "2"))
            throw new FormatException("Неизвестный режим возврата позиции.");
        foreach(var name in new[]{"returnFormat","requestId","returnOrigin","returnAck","mvc","control","callbackkey","callbackUrl"})
            if(query.TryGetValue(name,out var values) && values.Count!=1)
                throw new FormatException("Повтор параметра возврата позиции.");
        return new PositionReturn(address);
    }

    internal async Task<bool> SendAsync(IJSRuntime js,NavigationManager nav,IConfiguration config,
        string address,string section,int id,long version,string label,CancellationToken ct)
    {
        if(id<=0 || Sent || !Sending || nav.Uri!=address || owner.AbsoluteUri!=address ||
            !Allows(section,id,version) || ct.IsCancellationRequested)return false;
        Rejected=false;
        var uri=new Uri(address);
        var query=QueryHelpers.ParseQuery(uri.Query);
        string Read(string key)=>query.GetValueOrDefault(key).ToString();
        var format=Read("returnFormat");
        var items=string.Equals(format,"items",StringComparison.OrdinalIgnoreCase);
        var mvc=Read("mvc");
        var multiple=Read("return")=="2";
        var request=Read("requestId");
        var origin=Read("returnOrigin");
        var callback=query.ContainsKey("callbackkey") || query.ContainsKey("callbackUrl");
        if(Read("return") is not ("1" or "2") || format!="" && !items || mvc is not ("" or "0" or "1" or "4"))
            return false;
        if(query.ContainsKey("requestId") || query.ContainsKey("returnOrigin") || query.ContainsKey("returnAck"))
        {
            if(callback || mvc is "1" or "4" || !Guid.TryParseExact(request,"N",out _) ||
                query.ContainsKey("returnAck") && Read("returnAck")!="1" ||
                !ClayReturnOrigins.Allows(uri,origin,ClayReturnOrigins.For(config,"Payments")))return false;
            // При потере квитанции один и тот же PK двух секций не означает ту же строку.
            if(Read("returnAck")=="1")
            {
                pending=(section,id,version);
                pendingLabel??=label;
                label=pendingLabel;
            }
            object result=items ? new[]{new{value=id,label}} : multiple ? new[]{id} : id;
            var decision=await js.InvokeAsync<string>("claySelectAdvancedSearch.returnDecision",ct,request,result);
            Sent=decision=="Accepted";
            if(decision=="Rejected")
            {
                Rejected=true;
                pending=null;
                pendingLabel=null;
            }
        }
        else if(mvc is "1" or "4")
        {
            if(items || !callback || Read("control")=="")return false;
            if(query.ContainsKey("callbackkey") && string.IsNullOrWhiteSpace(Read("callbackkey")))return false;
            if(query.ContainsKey("callbackUrl"))
            {
                if(string.IsNullOrWhiteSpace(Read("callbackUrl")) ||
                   !Uri.TryCreate(new Uri(nav.BaseUri),Read("callbackUrl"),out var url))return false;
                var nested=QueryHelpers.ParseQuery(url.Query);
                if(nested.TryGetValue("callbackkey",out var inner))
                {
                    if(inner.Count!=1 || string.IsNullOrWhiteSpace(inner.ToString()) || query.ContainsKey("callbackkey"))return false;
                }
                if(nested.TryGetValue("control",out var control) && (control.Count!=1 || control.ToString()!=Read("control")))
                    return false;
            }
            Sent=await ClayDialogResult.ReturnAsync(js,nav,config,
                new[]{new{value=id.ToString(CultureInfo.InvariantCulture),label=""}},multiple);
        }
        else if(!callback && !items)
            Sent=await js.InvokeAsync<bool>("paymentPosition.legacy",ct,id);
        return Sent;
    }
}
