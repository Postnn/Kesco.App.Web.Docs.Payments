using System.Globalization;

namespace Kesco.App.Web.Docs.Payments;

/// <summary>Одинаковые правила суммы в строке и в диалоге. Незавершённый ввод остаётся текстом.</summary>
internal static class PositionAmount
{
    internal static decimal? Read(string? input)
    {
        var text=input?.Trim().Replace(',','.');
        if(string.IsNullOrEmpty(text) || text.EndsWith('.'))return null;
        var dot=text.IndexOf('.');
        if(dot>=0 && text[(dot+1)..].TrimEnd('0').Length>2)return null;
        return decimal.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) &&
            amount is >0 and <=922337203685477.58m ? amount : null;
    }
}
