using Clayzor.Lib.Entities.Documents;
using Clayzor.Lib.Entities.Documents.Payments.Bank;
using Clayzor.Lib.Web.Controls.Components.Documents;
using Clayzor.Lib.Web.Controls.Components.Form;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;

namespace Kesco.App.Web.Docs.Payments.Bank;

/// <summary>Журнал обмена одной организации и периода.</summary>
public partial class JournalPage
{
    private readonly CancellationTokenSource life=new();
    private readonly HashSet<int> marked=[];
    private readonly Dictionary<int,int?> currencies=[];
    private string? problem,notice;
    private BankClient[] clients=[];
    private int? org,client;
    private int size=50,page;
    private bool busy,reading,markUnknown;
    private bool Frozen=>busy || package!=null;
    private DateTime? from=DateTime.Today,to=DateTime.Today;
    private bool editingFrom,editingTo;
    private long fromRevision,toRevision;
    private Journal? journal;
    private BankPackage? package;
    private int Pages=>Math.Max(1,((journal?.Lines.Length??0)+size-1)/size);
    private BankClient[] Available=>clients.Where(x=>org==null || x.Organization==org).ToArray();
    private BankClient[] Organizations=>clients.Where(x=>client==null || x.Id==client).DistinctBy(x=>x.Organization).ToArray();
    private readonly Queue<string> registrations=new();
    private long generation;
    private DotNetObjectReference<JournalPage>? reference;

    /// <inheritdoc/>
    protected override Task OnInitializedAsync()=>Run(async ct=>
    {
        clients=await Service.Clients(ct);
        var query=QueryHelpers.ParseQuery(Nav.ToAbsoluteUri(Nav.Uri).Query);
        org=BankKeys.Read(query,"orgid");
        client=BankKeys.Read(query,"bcid");
        if(client!=null && org==null)org=clients.SingleOrDefault(x=>x.Id==client)?.Organization;
        if(org!=null && !Available.Any(x=>client==null || x.Id==client) || client!=null && org==null)
        {
            org=client=null;
            throw new DocumentRuleException("Банк-клиент недоступен.");
        }
        if(clients.Length==0)problem="Нет доступных банк-клиентов.";
    });

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if(!firstRender)return;
        reference=DotNetObjectReference.Create(this);
        await JS.InvokeVoidAsync("paymentFocus",life.Token);
    }

    private static string Number(BankLine x)=>string.IsNullOrWhiteSpace(x.Number)?"б/н":x.Number;
    private static string Currency(BankLine x)=>x.Archive?.Currency??(x.Exchange?.CurrencyCode switch {"810" or "643"=>"RUB","840"=>"USD","978"=>"EUR",var code=>code??""});
    private static string State(ExchangeRow row)=>string.Join(" · ",new[]{row.Exported!=null?"Выгружен":null,row.Imported!=null?"Загружен":null,row.Linked!=null?"Связан":null}.Where(x=>x!=null));
    private static IEnumerable<(ExchangeRow Entry,ArchiveRow Doc)> Pairs(Journal current)
    {
        var index=current.Lines.Where(x=>x.Exchange==null && x.Archive is {Loaded:false})
            .Select(x=>x.Archive!).ToLookup(x=>(x.Number,x.Date,x.Amount));
        foreach(var entry in current.Lines.Where(x=>x.Group==2).Select(x=>x.Exchange!))
            foreach(var doc in index[(entry.Number,entry.Date,entry.Amount)])
                if(BankLine.Match(current.Filter.Organization,doc,entry))yield return (entry,doc);
    }
    private void Reset(bool newFilter=true,bool keepSelection=false)
    {
        if(newFilter)generation++;
        page=0;
        journal=null;
        currencies.Clear();
        if(!keepSelection)marked.Clear();
        matches.Clear();
        notice=problem=null;
    }
    private void Organization(int? id)
    {
        if(Frozen)return;
        Reset();
        org=id;
        client=Available.Length==1 && id!=null?Available[0].Id:null;
    }
    private void Client(int? id)
    {
        if(Frozen)return;
        Reset();
        client=id;
        if(id!=null)org=clients.SingleOrDefault(x=>x.Id==id)?.Organization;
    }
    private void Clear(){if(!Frozen){Reset();org=client=null;}}
    private void RestoreDate(bool start)
    {
        if(start)fromRevision++;else toRevision++;
    }
    private void ConfirmDate(DateTime? value,bool start)
    {
        // Повторный выбор того же дня должен снять ошибку только у выбранного календаря.
        if(value==null || !(start?editingFrom:editingTo))return;
        ChangeDate(value,start);
        RestoreDate(start);
    }
    // При ошибке преобразования календарь сохраняет последнюю принятую дату
    // и не вызывает ValueChanged. Уже первый ввод отменяет выдачу и её квитанции.
    private void EditDate(ChangeEventArgs args,bool start)
    {
        if(Frozen && !reading){RestoreDate(start);return;}
        // Если пользователь вернул принятую дату, повторного DateChanged может не быть.
        var pending=!ClayDateText.TryParse(args.Value?.ToString(),DateTime.Today,out var typed) ||
            typed!=(start?from:to);
        Reset();
        if(start)editingFrom=pending;else editingTo=pending;
    }
    private void ChangeDate(DateTime? value,bool start)
    {
        if(Frozen && !reading){RestoreDate(start);return;}
        Reset();
        if(start){from=value;editingFrom=false;}
        else{to=value;editingTo=false;}
    }
    private void Today()
    {
        if(Frozen)return;
        Reset();
        // Явная замена периода сбрасывает также не принятый календарём текст.
        if(editingFrom)fromRevision++;
        if(editingTo)toRevision++;
        editingFrom=editingTo=false;
        from=to=DateTime.Today;
    }
    private void Step(int delta){if(!busy)page=Math.Clamp(page+delta,0,Pages-1);}
    private static readonly Clayzor.Lib.Entities.Documents.SZ.Choice[] sizes=[..new[]{10,25,50,100}.Select(n=>new Clayzor.Lib.Entities.Documents.SZ.Choice{Id=n,Title=n.ToString()})];
    private void PageSize(int n)
    {
        if(!busy && sizes.Any(x=>x.Id==n)){size=n;page=0;}
    }
    private void Select(int id,bool value)
    {
        if(busy || package!=null || journal?.Network!=true)return;
        if(!value)marked.Remove(id);
        else if(journal.Lines.Any(x=>x.CanExport && x.Archive?.DocumentId==id))marked.Add(id);
    }
    private void Unmark(){if(!busy && package==null)marked.Clear();}

    private void ForgetClient()
    {
        Reset();
        clients=[];
        org=client=null;
        package=null;
        markUnknown=false;
    }

    private async Task Run(Func<CancellationToken,Task> work)
    {
        if(busy || life.IsCancellationRequested)return;
        busy=true;
        problem=null;
        try{await work(life.Token);}
        catch(OperationCanceledException) when(life.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(ex is DocumentRuleException {AccessRevoked:true})ForgetClient();
            // При временном отказе дочернее окно вправе повторить только доставку
            // прежнему владельцу. Изменение фильтра и отзыв доступа инвалидируют его.
            else Reset(false,keepSelection:true);
            problem=ex switch
            {
                DocumentRuleException or FormatException=>ex.Message,
                DocumentConflictException=>"Данные изменились. Обновите журнал и проверьте выбор.",
                _=>"Не удалось подтвердить результат. Перед повтором перечитайте журнал."
            };
        }
        finally{busy=false;}
    }
    private Task Load()=>Frozen?Task.CompletedTask:Run(ct=>Reload(ct));
    private async Task Reload(CancellationToken ct,bool keepSelection=false)
    {
        var owner=generation;
        Reset(false,keepSelection);
        reading=true;
        try
        {
            if(clients.Length==0)clients=await Service.Clients(ct);
            if(owner!=generation || ct.IsCancellationRequested)return;
            if(org==null || from==null || to==null || editingFrom || editingTo)
                throw new DocumentRuleException("Укажите организацию и корректный период.");
            var data=await Service.Load(new(org.Value,client,DateOnly.FromDateTime(from.Value),DateOnly.FromDateTime(to.Value)),ct);
            if(owner!=generation || ct.IsCancellationRequested)return;
            HashSet<int> selected=[];
            foreach(var x in data.Lines)
            {
                if(data.CanMatch && x.Group==2 && x.Exchange is {} entry)
                {
                    var currency=await Service.Currency(entry,ct);
                    if(owner!=generation || ct.IsCancellationRequested)return;
                    currencies[entry.Id]=currency;
                }
                // При возврате сохраняется и явный выбор повторной выгрузки.
                if(data.Network && x.CanExport && x.Archive is {} doc &&
                    (keepSelection?marked.Contains(doc.DocumentId):x.Exchange?.Exported==null))
                    selected.Add(doc.DocumentId);
            }
            marked.Clear();
            marked.UnionWith(selected);
            journal=data;
            if(client!=null && !data.Network)notice="Выгрузка недоступна для этой сети или периода.";
        }
        catch(Exception ex) when(owner!=generation && ex is not DocumentRuleException {AccessRevoked:true}){}
        finally{reading=false;}
    }
    private Task Export()=>Run(async ct=>
    {
        if(journal==null || !journal.Network || package!=null || marked.Count==0)return;
        var ids=journal.Lines.Where(x=>x.CanExport && marked.Contains(x.Archive!.DocumentId)).Select(x=>x.Archive!.DocumentId).ToArray();
        if(ids.Length!=marked.Count)throw new DocumentConflictException();
        if(Pairs(journal).Any(x=>marked.Contains(x.Doc.DocumentId)))
        {
            problem="Перед выгрузкой проверьте совпадения с выпиской и сопоставьте документы.";
            return;
        }
        var prepared=await Service.Prepare(journal,ids,ct);
        notice="Файл подготовлен.";
        try{await JS.InvokeVoidAsync("paymentDownload",ct,prepared.Bytes.ToArray());}
        catch(JSException){throw new DocumentRuleException("Выдача файла не подтверждена. Отметки не менялись.");}
        package=prepared;
        notice="Файл передан браузеру. Проверьте скачивание перед отметкой.";
    });
    private void DropPackage()
    {
        if(busy)return;
        package=null;
        notice=markUnknown?"Перед следующей выгрузкой проверьте состояние в журнале.":"Отметки не изменены.";
        if(markUnknown)journal=null;
        markUnknown=false;
    }
    private Task Mark()=>Run(async ct=>
    {
        if(package is not {} issued || markUnknown)return;
        try
        {
            await Service.Mark(issued,ct);
            package=null;
        }
        catch(DocumentWriteException e) when(!e.Uncertain)
        {
            problem="Отметки не записаны. После проверки повторите только отметку без повторного скачивания.";
            return;
        }
        catch(DocumentRuleException e) when(e.AccessRevoked)
        {
            ForgetClient();
            problem="Доступ к БК отозван. Перед повтором сверьте журнал.";
            return;
        }
        catch(Exception ex)
        {
            markUnknown=true;
            problem=ex is DocumentConflictException or DocumentRuleException?
                "Условия выдачи изменились. Проверьте журнал и состав файла.":"Результат отметки неизвестен. Сверьте журнал.";
            return;
        }
        try {await Reload(ct);notice="Отметки выгрузки сохранены.";}
        catch(Exception){Reset();problem="Отметки сохранены. Повторите только чтение журнала.";}
    });
    private Task ReconcileMark()=>Run(async ct=>
    {
        if(!markUnknown || package is not {} issued)return;
        var fresh=await Service.Load(issued.Source.Filter,ct);
        if(fresh.Client!=issued.Source.Client || fresh.Actor!=issued.Source.Actor)throw new DocumentConflictException();
        var facts=issued.Ids.Select(id=>(Old:issued.Source.Lines.Single(x=>x.Archive?.DocumentId==id),
            New:fresh.Lines.SingleOrDefault(x=>x.Archive?.DocumentId==id))).ToArray();
        if(facts.All(x=>x.New?.Exchange is {Exported:not null} row && row.ExportedBy==fresh.Actor &&
           row.Exported!=x.Old.Exchange?.Exported && x.New.Archive==x.Old.Archive))
        {
            package=null;
            markUnknown=false;
            await Reload(ct);
            notice="Для всего состава подтверждены новые отметки выгрузки.";
        }
        else if(facts.All(x=>x.New==x.Old))
        {
            markUnknown=false;
            notice="Отметки не менялись. Повторите только отметку, без повторного скачивания.";
        }
        else problem="Состав или часть отметок изменилась. Автоматический повтор недоступен.";
    });
    private Task Pair(ExchangeRow row,int document,bool remove)=>Run(async ct=>
    {
        if(journal==null || package!=null)return;
        if(!await new ClayDocumentQuestions(Dialogs,true).ConfirmAsync(remove?"Снять сопоставление":"Сопоставить",
            $"Запись БК № {row.Id}, документ № {document}, сумма {row.Amount:N2}.",ct))return;
        await Service.Pair(journal,row.Id,document,remove,ct);
        await Reload(ct,keepSelection:true);
        notice=remove?"Сопоставление снято.":"Сопоставление сохранено.";
    });
    private readonly Dictionary<int,int> matches=[];
    private void PickMatch(int record,int document,bool selected)
    {
        if(busy || package!=null)return;
        if(!selected)matches.Remove(record);
        else if(matches.Any(x=>x.Key!=record && x.Value==document))
            problem="Документ уже выбран для другой записи.";
        else matches[record]=document;
    }
    private Task AcceptPairs()=>Run(async ct=>
    {
        if(journal==null || package!=null || matches.Count==0)return;
        var pairs=matches.Select(x=>(x.Key,x.Value)).ToArray();
        if(!await new ClayDocumentQuestions(Dialogs,true).ConfirmAsync("Сопоставление",
            $"Сохранить выбранные пары ({pairs.Length}) одной операцией?",ct))return;
        await Service.MatchAll(journal,pairs,ct);
        await Reload(ct,keepSelection:true);
        notice="Пары сопоставлены. Проверьте оставшийся выбор для выгрузки.";
    });
    private Task Help()=>Windows.OpenAsync(Nav.ToAbsoluteUri("BC/Hlp/help.htm").ToString(),"payment.help",life.Token);
    private async Task<string> Register(CancellationToken ct)
    {
        // Второй редактор не лишает первый возможности подтвердить свою запись в том же списке.
        var id=Guid.NewGuid().ToString("N");
        if(registrations.Count>=32)await JS.InvokeVoidAsync("clayFormWindow.unregisterRefresh",ct,registrations.Dequeue());
        registrations.Enqueue(id);
        await JS.InvokeVoidAsync("clayFormWindow.registerRefresh",ct,id,reference,generation);
        return id;
    }

    private Task Upload()=>Run(async ct=>
    {
        if(client==null || org==null || package!=null)return;
        var registration=await Register(ct);
        if(!await Windows.OpenAsync(Nav.ToAbsoluteUri($"BC/Import/browse.aspx?bcid={client}&orgid={org}").ToString(),
            registration+".import",ct,registration))problem="Разрешите открытие окна.";
    });
    private Task OpenDoc(int kind,int? id,int? record)=>Run(async ct=>
    {
        if(journal==null || kind is not (2066 or 2259 or 2339))return;
        var path=$"f{kind}.aspx?"+(id==null?$"bcid={record}":$"Id={id}");
        var registration=await Register(ct);
        if(!await Windows.OpenAsync(Nav.ToAbsoluteUri(path).ToString(),registration,ct,registration))
            problem="Разрешите открытие окна.";
    });

    /// <summary>Подтверждение после полного чтения, без повторного вызова команды ребёнка.</summary>
    [JSInvokable]
    public async Task<bool> RefreshFromChildAsync(long attempt)
    {
        if(attempt!=generation || Frozen || editingFrom || editingTo || org==null || life.IsCancellationRequested)return false;
        // JSInvokable, в отличие от EventCallback, не рисует ожидание автоматически.
        var pending=Run(ct=>Reload(ct,keepSelection:true));
        if(!pending.IsCompleted)await InvokeAsync(StateHasChanged);
        await pending;
        if(life.IsCancellationRequested)return false;
        await InvokeAsync(StateHasChanged);
        return attempt==generation && journal!=null && problem==null;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        life.Cancel();
        try
        {
            while(registrations.TryDequeue(out var registration))
                await JS.InvokeVoidAsync("clayFormWindow.unregisterRefresh",registration);
        }
        catch(JSDisconnectedException){}
        finally {reference?.Dispose();life.Dispose();}
    }
}
