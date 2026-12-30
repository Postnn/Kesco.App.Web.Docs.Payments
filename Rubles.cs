using System.Globalization;

namespace Kesco.App.Web.Docs.Payments;

internal static class Rubles
{
    private static readonly string[] Units=["","один","два","три","четыре","пять","шесть","семь","восемь","девять",
        "десять","одиннадцать","двенадцать","тринадцать","четырнадцать","пятнадцать","шестнадцать","семнадцать","восемнадцать","девятнадцать"];
    private static readonly string[] Tens=["","","двадцать","тридцать","сорок","пятьдесят","шестьдесят","семьдесят","восемьдесят","девяносто"];
    private static readonly string[] Hundreds=["","сто","двести","триста","четыреста","пятьсот","шестьсот","семьсот","восемьсот","девятьсот"];
    private static readonly string[][] Groups=[["рубль","рубля","рублей"],["тысяча","тысячи","тысяч"],["миллион","миллиона","миллионов"],
        ["миллиард","миллиарда","миллиардов"],["триллион","триллиона","триллионов"]];

    private static string Form(long n,string[] names)=>names[n%100 is >=11 and <=14?2:(n%10) switch {1=>0,2 or 3 or 4=>1,_=>2}];
    internal static string Words(decimal? amount)
    {
        if(amount is not >=0 or >=1_000_000_000_000_000m || decimal.Round(amount.Value,2)!=amount)return "";
        var whole=(long)amount.Value;
        var cents=(int)((amount.Value-whole)*100);
        var pieces=new List<string>();
        var rest=whole;
        for(var level=0;rest>0;level++,rest/=1000)
        {
            var n=(int)(rest%1000);
            if(n==0)continue;
            var number=n%100;
            var unit=number<20?number:number%10;
            string[] parts=[Hundreds[n/100],Tens[number/10],level==1 && unit is 1 or 2?unit==1?"одна":"две":Units[unit],
                level>0?Form(n,Groups[level]):""];
            pieces.Insert(0,string.Join(" ",parts.Where(x=>x!="")));
        }
        if(whole==0)pieces.Add("ноль");
        pieces.Add(Form(whole,Groups[0]));
        pieces.Add($"{cents:00} "+Form(cents,["копейка","копейки","копеек"]));
        var result=string.Join(" ",pieces);
        return char.ToUpper(result[0],CultureInfo.GetCultureInfo("ru-RU"))+result[1..];
    }
}
