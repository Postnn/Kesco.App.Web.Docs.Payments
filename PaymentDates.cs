using Microsoft.Extensions.Caching.Memory;

namespace Kesco.App.Web.Docs.Payments;

/// <summary>Последние календарные значения сотрудника без данных карточек и общего состояния редакторов.</summary>
internal sealed class PaymentDates(IMemoryCache cache)
{
    internal DateOnly Read(int actor,bool paid,DateOnly fallback)=>
        actor>0 && cache.TryGetValue<DateOnly>((typeof(PaymentDates),actor,paid),out var value)?value:fallback;

    internal void Remember(int actor,bool paid,DateOnly value)
    {
        if(actor>0 && value.Year>=1900)
            cache.Set((typeof(PaymentDates),actor,paid),value,TimeSpan.FromHours(12));
    }
}
