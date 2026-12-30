namespace Kesco.App.Web.Docs.Payments;

/// <summary>Необязательный виртуальный каталог задаётся конфигурацией хоста до маршрутизации.</summary>
internal static class PaymentPath
{
    internal static void Use(IApplicationBuilder app,string? path)
    {
        if(path is {Length:>0} prefix)
        {
            if(!prefix.StartsWith('/') || prefix.Split('/').Skip(1).Any(x=>x.Length==0 || x is "." or ".." ||
                x.Any(c=>!char.IsLetterOrDigit(c) && c is not ('-' or '_' or '.'))))
                throw new InvalidOperationException("Некорректный базовый путь приложения.");
            app.UsePathBase(prefix);
        }
    }
}
