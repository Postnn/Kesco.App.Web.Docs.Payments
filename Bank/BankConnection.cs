using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Kesco.App.Web.Docs.Payments.Bank;

/// <summary>Адрес первого запроса задаёт только серверная корневая форма. После обрыва нужна новая HTTP-загрузка.</summary>
internal sealed class BankConnection:CircuitHandler
{
    private bool invalid;
    internal string? Address {get;private set;}
    internal void Bind(string? serverAddress)
    {
        if(!invalid)Address=serverAddress;
    }

    /// <inheritdoc/>
    public override Task OnConnectionDownAsync(Circuit circuit,CancellationToken cancellationToken)
    {
        invalid=true;
        Address=null;
        return Task.CompletedTask;
    }
}
