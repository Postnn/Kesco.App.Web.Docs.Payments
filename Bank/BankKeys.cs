using System.Globalization;
using Microsoft.Extensions.Primitives;

namespace Kesco.App.Web.Docs.Payments.Bank;

internal static class BankKeys
{
    internal static int? Read(Dictionary<string,StringValues> query,string key)
    {
        if(!query.TryGetValue(key,out var text))return null;
        return text.Count==1 && int.TryParse(text[0],NumberStyles.None,CultureInfo.InvariantCulture,out var id) && id>0
            ?id:throw new FormatException("Неверный параметр "+key);
    }
}
