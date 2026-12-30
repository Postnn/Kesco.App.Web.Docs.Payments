using System.Globalization;
using System.Text.Json;
using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.Payments.Bank;
using Microsoft.AspNetCore.Http.Features;

namespace Kesco.App.Web.Docs.Payments.Bank;

/// <summary>Совместимые команды V3. Только авторизованный AJAX с проверенным Origin.</summary>
internal static class BankEndpoints
{
    internal static void Map(WebApplication host)
    {
        host.MapPost("/BC/Import/uploader.ashx",Upload).RequireAuthorization();
        host.MapPost("/BC/Export/Export.ashx",Export).RequireAuthorization();
    }

    private static bool Allowed(HttpContext http,long limit)
    {
        var request=http.Request;
        http.Response.Headers.CacheControl="private, no-store";
        if(http.User.Identity?.IsAuthenticated!=true || request.Headers.Origin.Count!=1 ||
           !string.Equals(request.Headers.Origin.ToString(),request.Scheme+"://"+request.Host,StringComparison.OrdinalIgnoreCase) ||
           request.Headers["X-Requested-With"]!="XMLHttpRequest" ||
           request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin") ||
           request.ContentLength is not >0 || request.ContentLength>limit)return false;
        if(http.Features.Get<IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} size)size.MaxRequestBodySize=limit;
        return true;
    }

    private static async Task<IResult> Upload(HttpContext http,IBankJournal journal,CancellationToken ct)
    {
        if(!Allowed(http,BankCodec.Limit+65536))return Results.StatusCode(403);
        if(!http.Request.HasFormContentType || http.Request.ContentType?.StartsWith("multipart/form-data;",StringComparison.OrdinalIgnoreCase)!=true)
            return Results.BadRequest();
        try
        {
            var args=Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(http.Request.QueryString.Value);
            var org=BankKeys.Read(args,"orgid");
            var client=BankKeys.Read(args,"bcid");
            if(org==null || client==null)return Results.BadRequest();
            var data=await http.Request.ReadFormAsync(ct);
            if(data.Files.Count!=1 || data.Files[0].Name!="uploadfile" || data.Files[0].Length is 0 or >BankCodec.Limit)
                return Results.BadRequest();
            using var buffer=new MemoryStream();
            await data.Files[0].CopyToAsync(buffer,ct);
            var preview=await journal.Preview(client.Value,org.Value,buffer.ToArray(),ct);
            var dates=preview.Statement.Rows.Count==0?[]:await journal.Import(preview,ct);
            return Results.Json(new {dates=string.Join(", ",dates.Select(x=>x.ToString("dd.MM.yy",CultureInfo.InvariantCulture))),
                errors=string.Join(Environment.NewLine,preview.Statement.Errors)});
        }
        catch(Exception e) when(e is DocumentRuleException or InvalidDataException or FormatException)
        {
            return Results.Json(new {dates="",errors="Проверьте параметры, доступ к БК и формат выписки."});
        }
        catch(Exception) when(!ct.IsCancellationRequested)
        {
            return Results.Json(new {dates="",errors="Загрузка не подтверждена. Сверьте журнал до повтора."});
        }
    }

    private sealed record Request(string DateFrom,string DateTo,string[] Ids);

    private static async Task<IResult> Export(HttpContext http,IBankJournal journal,CancellationToken ct)
    {
        if(!Allowed(http,65536))return Results.StatusCode(403);
        if(!http.Request.HasJsonContentType())return Results.BadRequest();
        try
        {
            var request=await JsonSerializer.DeserializeAsync<Request>(http.Request.Body,
                new JsonSerializerOptions(JsonSerializerDefaults.Web){AllowDuplicateProperties=false,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow},ct);
            if(request?.Ids is not {Length:>0 and <=1000} ||
               !DateOnly.TryParseExact(request.DateFrom,"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var from) ||
               !DateOnly.TryParseExact(request.DateTo,"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var to) ||
               request.Ids.Any(s=>!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var id) || id<=0))
                return Results.BadRequest();
            var ids=request.Ids.Select(x=>int.Parse(x,CultureInfo.InvariantCulture)).ToArray();
            if(ids.Distinct().Count()!=ids.Length)return Results.BadRequest();
            // Отсутствие bcid в V3 допускает только один подходящий БК для всей выборки.
            Journal? selected=null;
            foreach(var client in await journal.Clients(ct))
            {
                var data=await journal.Load(new(client.Organization,client.Id,from,to),ct);
                if(!ids.All(id=>data.Lines.Any(x=>x.Archive?.DocumentId==id && x.CanExport)))continue;
                if(selected!=null)return Results.Conflict();
                selected=data;
            }
            if(selected==null)return Results.StatusCode(403);
            var package=await journal.Prepare(selected,ids,ct);
            return Results.File(package.Bytes.ToArray(),"application/octet-stream","1с_to_kl.txt");
        }
        catch(JsonException){return Results.BadRequest();}
        catch(DocumentRuleException){return Results.StatusCode(403);}
        catch(Exception) when(!ct.IsCancellationRequested){return Results.Conflict();}
    }
}
