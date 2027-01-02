using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// In-memory sample backend for the explicitly chosen demo. Nothing is persisted or sent anywhere:
/// every instance starts from the same generated sample (twelve UTC months), and a reload discards all changes.
/// It applies the same validation as the live client and the backend's customization rules, prevents overdrafts,
/// honours idempotency keys, and enforces optimistic versions on the profile and on entry annotations.
/// </summary>
public sealed class DemoSpendingBackend : ISpendingBackend
{
    public const string DemoDisplayName = "Demo explorer";

    private static readonly Guid Usd = new("6a1f1d0e-0000-4000-8000-000000000840");
    private static readonly Guid Eur = new("6a1f1d0e-0000-4000-8000-000000000978");
    private static readonly Guid Jpy = new("6a1f1d0e-0000-4000-8000-000000000392");

    private static readonly WalletOption Everyday = new(new("d3a0a000-0000-4000-8000-000000000001"), "Everyday", Usd, "USD");
    private static readonly WalletOption Savings = new(new("d3a0a000-0000-4000-8000-000000000002"), "Savings", Usd, "USD");
    private static readonly WalletOption Cash = new(new("d3a0a000-0000-4000-8000-000000000003"), "Cash", Usd, "USD");
    private static readonly WalletOption Travel = new(new("d3a0a000-0000-4000-8000-000000000004"), "Travel fund", Eur, "EUR");
    private static readonly WalletOption Japan = new(new("d3a0a000-0000-4000-8000-000000000005"), "Japan trip", Jpy, "JPY");
    private static readonly WalletOption[] Catalog = [Everyday, Savings, Cash, Travel, Japan];

    private static readonly Guid Recurring = new("1abe1000-0000-4000-8000-000000000001");
    private static readonly Guid Lisbon = new("1abe1000-0000-4000-8000-000000000002");
    private static readonly Guid Work = new("1abe1000-0000-4000-8000-000000000003");

    private readonly TimeProvider _clock;
    private readonly List<DemoWallet> _wallets = [];
    private readonly List<SpendingEntry> _entries = [];
    private readonly HashSet<string> _appliedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, List<(SpendingPhoto Photo, byte[] Bytes)>> _photos = [];
    private SpendingCustomization _profile;

    public DemoSpendingBackend(TimeProvider clock)
    {
        _clock = clock;
        _profile = SpendingCustomization.CreateDefault() with { Version = 1 };
        Seed();
    }

    /// <summary>Simulated network latency so loading and double-submit states are visible.</summary>
    public TimeSpan Latency { get; init; } = TimeSpan.FromMilliseconds(250);

    public async Task<(List<SpendingWallet> Wallets, List<WalletOption> Options)> GetWalletsAsync(CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        return (_wallets.Select(x => x.ToContract(_profile.Wallets.FirstOrDefault(p => p.WalletId == x.Id)?.Name)).ToList(), Catalog.ToList());
    }

    public async Task<List<SpendingEntry>> GetActivityAsync(DateTime month, IReadOnlyList<SpendingWallet> wallets, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        var start = new DateTimeOffset(month.Year, month.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(1);
        var visible = wallets.Select(x => x.Id).ToHashSet();
        // Like the live service: the effective date places the entry, and category names reflect renames.
        return _entries.Where(x => x.Date >= start && x.Date < end && visible.Contains(x.WalletId))
            .Select(x => x.CategoryId is { } id && _profile.Categories.FirstOrDefault(c => c.Id == id) is { } c ? x with { Category = c.Name } : x)
            .Select(x => _photos.TryGetValue(x.Id, out var list) ? x with { Photos = list.Select(p => p.Photo).ToList() } : x)
            .OrderByDescending(x => x.Date).ToList();
    }

    public async Task CreateWalletAsync(Guid typeId, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        var option = Catalog.FirstOrDefault(x => x.Id == typeId)
            ?? throw new SpendingException("Choose a wallet type to create.");
        if (_wallets.Any(x => x.Option.Id == typeId))
            throw new SpendingException($"You already have a {option.Name} wallet.");
        _wallets.Add(new DemoWallet(Guid.NewGuid(), option, 0m));
    }

    public async Task<Guid> RecordAsync(EntryCommand command, SpendingWallet wallet, CancellationToken ct = default)
    {
        SpendingApiClient.ValidateEntry(command, wallet);
        await SimulateAsync(ct);
        if (_keyedEntries.TryGetValue(command.Key, out var replayed)) return replayed;
        var target = Find(wallet.Id);
        if (command.Kind == EntryKind.Expense && command.Amount > target.Balance)
            throw new SpendingException($"{target.Option.Name} only has {SpendingMoney.Format(target.Balance, target.Option.Currency)} available.");
        var now = _clock.GetUtcNow();
        var at = EffectiveDate(command.EffectiveAt, now);
        var category = ResolveCategory(command.CategoryId, command.Category, command.Kind);
        var labels = CheckLabels(command.LabelIds);
        target.Balance += command.Kind == EntryKind.Income ? command.Amount : -command.Amount;
        var id = Guid.NewGuid();
        _entries.Add(new SpendingEntry(id, Guid.NewGuid(), target.Id, at, command.Kind,
            command.Amount, target.Option.Currency, category.Name, command.Note.Trim()) { CategoryId = category.Id, LabelIds = labels });
        _appliedKeys.Add(command.Key);
        _keyedEntries[command.Key] = id;
        return id;
    }

    private readonly Dictionary<string, Guid> _keyedEntries = new(StringComparer.Ordinal);

    /// <summary>
    /// Demo receipt photos live only in this browser's memory and vanish on reload. Like the live service: up to five
    /// per entry, 10 MB, JPEG/PNG/WebP (checked by signature here; the live service checks the full file structure).
    /// </summary>
    public async Task<SpendingPhoto> AttachPhotoAsync(Guid entryId, byte[] bytes, string contentType, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        if (_entries.All(e => e.Id != entryId)) throw new SpendingException("Entry not found.");
        if (bytes.Length < 64 || bytes.Length > SpendingPhotoLimits.MaxBytes) throw new SpendingException("Photos can be up to 10 MB.");
        var type = SniffImage(bytes) ?? throw new SpendingException("Choose a JPEG, PNG or WebP photo.");
        var list = _photos.TryGetValue(entryId, out var existing) ? existing : _photos[entryId] = [];
        if (list.Count >= SpendingPhotoLimits.MaxPerEntry)
            throw new SpendingException($"An entry can have up to {SpendingPhotoLimits.MaxPerEntry} photos. Remove one first.");
        var photo = new SpendingPhoto { Id = Guid.NewGuid(), EntryId = entryId, ContentType = type, SizeBytes = bytes.Length, CreatedAt = _clock.GetUtcNow().UtcDateTime };
        list.Add((photo, bytes.ToArray()));
        return photo;
    }

    public async Task RemovePhotoAsync(Guid entryId, Guid photoId, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        if (!_photos.TryGetValue(entryId, out var list) || list.RemoveAll(p => p.Photo.Id == photoId) == 0)
            throw new SpendingException("Photo not found.");
    }

    public Task<SpendingPhotoUrl> GetPhotoUrlAsync(Guid entryId, Guid photoId, CancellationToken ct = default)
    {
        var match = _photos.TryGetValue(entryId, out var list) ? list.FirstOrDefault(p => p.Photo.Id == photoId) : default;
        if (match.Bytes is null) throw new SpendingException("Photo not found.");
        return Task.FromResult(new SpendingPhotoUrl
        {
            PhotoId = photoId, Url = $"data:{match.Photo.ContentType};base64,{Convert.ToBase64String(match.Bytes)}", ExpiresAt = DateTime.MaxValue
        });
    }

    private static string? SniffImage(ReadOnlySpan<byte> b) =>
        b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length > 12 && b[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png"
        : b.Length > 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    public async Task TransferAsync(TransferCommand command, SpendingWallet source, SpendingWallet target, CancellationToken ct = default)
    {
        SpendingApiClient.ValidateTransfer(command, source, target);
        await SimulateAsync(ct);
        if (_appliedKeys.Contains(command.Key)) return;
        var from = Find(source.Id);
        var to = Find(target.Id);
        if (command.Amount > from.Balance)
            throw new SpendingException($"{from.Option.Name} only has {SpendingMoney.Format(from.Balance, from.Option.Currency)} available.");
        ApplyTransfer(from, to, command.Amount, _clock.GetUtcNow());
        _appliedKeys.Add(command.Key);
    }

    public async Task<SpendingCustomization> GetCustomizationAsync(CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        return _profile;
    }

    public async Task<SpendingCustomization> SaveCustomizationAsync(SpendingCustomization profile, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        if (profile.Version != _profile.Version)
            throw new SpendingException("Your settings were changed somewhere else. The latest version is loaded; make your change again.");
        CustomizationRules.Validate(_profile, profile, _wallets.Select(x => x.ToContract(null)).ToList());
        _profile = profile with { Version = _profile.Version + 1 };
        return _profile;
    }

    /// <summary>
    /// Same rules as the live service: any of the owner's categories of the entry's kind (archived included) or none,
    /// any of the owner's labels (archived included, at most 20, no repeats), a note under 200 characters, a UTC date from
    /// 1900 to now, and the current annotation version. Transfers and adjustments can carry a note, labels and a date
    /// but no category.
    /// </summary>
    public async Task<SpendingEntryAnnotation> AnnotateEntryAsync(SpendingEntryAnnotation annotation, CancellationToken ct = default)
    {
        await SimulateAsync(ct);
        var index = _entries.FindIndex(x => x.Id == annotation.EntryId);
        if (index < 0) throw new SpendingException("That entry is no longer available. Refresh and try again.");
        var entry = _entries[index];
        if (annotation.Version != entry.AnnotationVersion)
            throw new SpendingException("This entry was changed somewhere else. The latest version is shown; make your change again.");
        if (annotation.Note.Length > 200) throw new SpendingException("Keep the note under 200 characters.");
        var at = EffectiveDate(annotation.EffectiveAt, _clock.GetUtcNow());
        var kind = entry.Kind is EntryKind.Income or EntryKind.Expense ? entry.Kind.ToString() : null;
        SpendingCategory? category = null;
        if (annotation.CategoryId is { } id)
            category = _profile.Categories.FirstOrDefault(c => c.Id == id && c.Kind == kind)
                ?? throw new SpendingException("Choose your own category of the correct entry type.");
        var labels = CheckLabels(annotation.LabelIds);
        _entries[index] = entry with
        {
            Date = at, Category = category?.Name ?? entry.Category, Note = annotation.Note.Trim(), CategoryId = category?.Id ?? (kind is null ? null : entry.CategoryId),
            LabelIds = labels, AnnotationVersion = entry.AnnotationVersion + 1
        };
        return annotation with { Version = entry.AnnotationVersion + 1, Note = annotation.Note.Trim() };
    }

    public static readonly DateTimeOffset MinimumDate = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private DemoWallet Find(Guid id) => _wallets.FirstOrDefault(x => x.Id == id)
        ?? throw new SpendingException("That wallet is no longer available. Refresh and try again.");

    /// <summary>The entry's UTC date: now when not given; never in the future and not before 1900 (the backend's rule).</summary>
    private static DateTimeOffset EffectiveDate(DateTime? requested, DateTimeOffset now)
    {
        if (requested is not { } value) return now;
        var at = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
        if (at > now) throw new SpendingException("Choose today or an earlier date.");
        if (at < MinimumDate) throw new SpendingException("Choose a date from 1900 onward.");
        return at;
    }

    /// <summary>Like the live service: a given id must be one of the owner's categories of that kind (archived included).</summary>
    private SpendingCategory ResolveCategory(Guid? id, string name, EntryKind kind)
    {
        var kindName = kind.ToString();
        if (id is { } given)
            return _profile.Categories.FirstOrDefault(c => c.Id == given && c.Kind == kindName)
                ?? throw new SpendingException("Choose your own category and labels.");
        return _profile.Categories.FirstOrDefault(c => c.Kind == kindName && (c.LegacyName == name || c.Name == name))
            ?? _profile.Categories.First(c => c.Kind == kindName && c.LegacyName is "Other" or "Other income");
    }

    /// <summary>Like the live service: the owner's labels (archived included), no repeats, at most 20.</summary>
    private List<Guid> CheckLabels(IReadOnlyList<Guid>? ids)
    {
        var list = (ids ?? []).ToList();
        if (list.Count > CustomizationRules.MaxLabelsPerEntry || list.Distinct().Count() != list.Count || list.Any(id => _profile.Labels.All(l => l.Id != id)))
            throw new SpendingException("Choose your own category and labels.");
        return list;
    }

    private async Task SimulateAsync(CancellationToken ct)
    {
        if (Latency > TimeSpan.Zero) await Task.Delay(Latency, ct);
        ct.ThrowIfCancellationRequested();
    }

    private void ApplyTransfer(DemoWallet from, DemoWallet to, decimal amount, DateTimeOffset at)
    {
        var operation = Guid.NewGuid();
        from.Balance -= amount;
        to.Balance += amount;
        _entries.Add(new SpendingEntry(Guid.NewGuid(), operation, from.Id, at, EntryKind.Transfer, amount,
            from.Option.Currency, "Transfer", $"To {to.Option.Name}"));
        _entries.Add(new SpendingEntry(Guid.NewGuid(), operation, to.Id, at, EntryKind.Transfer, amount,
            to.Option.Currency, "Transfer", $"From {from.Option.Name}"));
    }

    // ── Sample data ────────────────────────────────────────────────────────────────────────────

    private void Seed()
    {
        var now = _clock.GetUtcNow();
        var thisMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var firstMonth = thisMonth.AddMonths(-11);
        var everyday = new DemoWallet(Guid.NewGuid(), Everyday, 620.25m);
        var savings = new DemoWallet(Guid.NewGuid(), Savings, 1_200m);
        var travel = new DemoWallet(Guid.NewGuid(), Travel, 900m);
        _wallets.AddRange([everyday, savings, travel]);

        _profile = _profile with
        {
            Labels =
            [
                new SpendingLabel { Id = Recurring, Name = "Recurring", Color = "#2a78d6" },
                new SpendingLabel { Id = Lisbon, Name = "Lisbon trip", Color = "#1baf7a" },
                new SpendingLabel { Id = Work, Name = "Work", Color = "#6250d6" }
            ],
            Wallets =
            [
                new WalletPresentation { WalletId = everyday.Id, Name = "Everyday", Color = "#2a78d6", Icon = "Wallet", Order = 0 },
                new WalletPresentation { WalletId = savings.Id, Name = "Savings", Color = "#008300", Icon = "PiggyBank", Order = 1 },
                new WalletPresentation { WalletId = travel.Id, Name = "Travel fund", Color = "#1baf7a", Icon = "Plane", Order = 2 }
            ],
            Preferences = new SpendingPreferences { MainCurrency = "USD", DefaultWalletId = everyday.Id }
        };
        Guid CategoryId(string legacy) => _profile.Categories.First(c => c.LegacyName == legacy).Id;
        var month0 = thisMonth.UtcDateTime;
        DateTime Day(DateTime month, int day) => month.AddDays(day - 1);
        _profile = _profile with
        {
            Budgets =
            [
                new SpendingBudget
                {
                    Id = new("b0d6e700-0000-4000-8000-000000000001"), Name = "Food & groceries", Currency = "USD", Amount = 900m,
                    From = month0, To = month0.AddMonths(1), CategoryIds = [CategoryId("Food & drink"), CategoryId("Groceries")]
                },
                new SpendingBudget
                {
                    Id = new("b0d6e700-0000-4000-8000-000000000002"), Name = "Fun money", Currency = "USD", Amount = 90m,
                    From = month0, To = month0.AddMonths(1), CategoryIds = [CategoryId("Entertainment"), CategoryId("Shopping")]
                },
                new SpendingBudget
                {
                    Id = new("b0d6e700-0000-4000-8000-000000000003"), Name = "Lisbon trip", Currency = "EUR", Amount = 400m,
                    From = Day(month0.AddMonths(-2), 1), To = month0.AddMonths(1), LabelIds = [Lisbon]
                }
            ]
        };

        // Fixed seed: every demo session starts from the same sample.
        var random = new Random(20261115);
        var plan = new List<(DateTimeOffset At, Action<DateTimeOffset> Apply)>();
        var index = 0;
        for (var month = firstMonth; month <= thisMonth; month = month.AddMonths(1), index++)
        {
            var days = DateTime.DaysInMonth(month.Year, month.Month);
            var m = month;
            DateTimeOffset At(int day, int hour, int minute = 0) => m.AddDays(Math.Min(day, days) - 1).AddHours(hour).AddMinutes(minute);

            plan.Add((At(1, 8), at => Income(everyday, at, 4_200m, "Salary", "Monthly salary")));
            plan.Add((At(1, 9), at => ApplyTransfer(everyday, savings, 600m, at)));
            var cashback = Money(random, 8m, 26m);
            plan.Add((At(3, 7), at => Income(everyday, at, cashback, "Other income", "Card cashback")));
            if (index % 4 == 2) { var sold = Money(random, 60m, 240m); plan.Add((At(9, 15), at => Income(everyday, at, sold, "Other income", "Sold on marketplace"))); }
            plan.Add((At(2, 10), at => Expense(everyday, at, 1_450m, "Home", "Rent", Recurring)));
            var power = Money(random, month.Month is 12 or 1 or 2 or 7 or 8 ? 82m : 46m, month.Month is 12 or 1 or 2 or 7 or 8 ? 118m : 70m);
            plan.Add((At(6, 19), at => Expense(everyday, at, power, "Home", "Electricity bill", Recurring)));
            plan.Add((At(9, 12), at => Expense(everyday, at, 39.99m, "Home", "Internet", Recurring)));
            if (random.Next(3) > 0)
            {
                var freelance = Money(random, 280m, 960m);
                plan.Add((At(15, 17), at => Income(everyday, at, freelance, "Freelance", "Website copy project", Work)));
            }
            plan.Add((At(18, 7), at => Expense(everyday, at, 45m, "Health", "Gym membership", Recurring)));
            plan.Add((At(12, 20), at => Expense(everyday, at, 15.49m, "Entertainment", "Streaming subscription", Recurring)));

            for (var day = 3; day <= days; day += 4)
            {
                var d = day;
                var amount = Money(random, 58m, 142m);
                var note = Pick(random, "Weekly shop", "Farmers market", "Supermarket top-up");
                plan.Add((At(d, 18, random.Next(60)), at => Expense(everyday, at, amount, "Groceries", note)));
            }
            for (var day = 2; day <= days; day += 2)
            {
                var d = day;
                var amount = Money(random, 4.5m, 32m);
                var note = Pick(random, "Coffee", "Bakery", "Team lunch", "Takeaway dinner", "Smoothie");
                plan.Add((At(d, 8 + random.Next(12), random.Next(60)), at => Expense(everyday, at, amount, "Food & drink", note, note == "Team lunch" ? Work : null)));
            }
            for (var day = 4; day <= days; day += 5)
            {
                var d = day;
                var amount = Money(random, 2.75m, 48m);
                var note = Pick(random, "Metro top-up", "Fuel", "Ride home", "Bike repair");
                plan.Add((At(d, 7 + random.Next(13), random.Next(60)), at => Expense(everyday, at, amount, "Transport", note)));
            }
            var shoppingDay = 7 + random.Next(14);
            var shopping = Money(random, 38m, 160m);
            var shoppingNote = Pick(random, "Running shoes", "Books", "Kitchen tools");
            plan.Add((At(shoppingDay, 15), at => Expense(everyday, at, shopping, "Shopping", shoppingNote)));
            if (random.Next(2) == 0)
            {
                var funDay = 10 + random.Next(15);
                plan.Add((At(funDay, 21), at => Expense(everyday, at, 36m, "Entertainment", "Concert tickets")));
            }
            var pharmacy = Money(random, 9m, 28m);
            plan.Add((At(21, 13), at => Expense(everyday, at, pharmacy, "Health", "Pharmacy")));

            // Seasonal and one-off spending so the trends have shape.
            if (month.Month == 12) { var gifts = Money(random, 340m, 480m); plan.Add((At(14, 16), at => Expense(everyday, at, gifts, "Shopping", "Holiday gifts"))); }
            if (month.Month is 6 or 7) plan.Add((At(5, 10), at => Expense(everyday, at, 618m, "Travel", "Summer flights")));
            if (index == 4) plan.Add((At(19, 11), at => Expense(everyday, at, 1_149m, "Shopping", "New laptop")));
            if (index == 7) plan.Add((At(8, 9), at => Expense(everyday, at, 540m, "Transport", "Car insurance (yearly)")));
            if (index % 3 == 0) plan.Add((At(27, 18), at => Income(everyday, at, 120m, "Gift", "Birthday money")));

            // A second currency, kept entirely separate in every total.
            if (index % 3 == 1) plan.Add((At(5, 11), at => Income(travel, at, 150m, "Gift", "Birthday gift")));
            var cafe = Money(random, 14m, 38m);
            var train = Money(random, 18m, 64m);
            var bus = Money(random, 9m, 30m);
            plan.Add((At(11, 13), at => Expense(travel, at, cafe, "Food & drink", "Café in Lisbon", Lisbon)));
            plan.Add((At(13, 9), at => Expense(travel, at, train, "Travel", "Train tickets", Lisbon)));
            plan.Add((At(24, 16), at => Expense(travel, at, bus, "Transport", "Airport bus", Lisbon)));
        }

        foreach (var (at, apply) in plan.Where(x => x.At <= now).OrderBy(x => x.At)) apply(at);
    }

    private void Income(DemoWallet wallet, DateTimeOffset at, decimal amount, string category, string note, Guid? label = null)
    {
        wallet.Balance += amount;
        Add(wallet, at, EntryKind.Income, amount, category, note, label);
    }

    private void Expense(DemoWallet wallet, DateTimeOffset at, decimal amount, string category, string note, Guid? label = null)
    {
        if (amount > wallet.Balance) return; // The sample never overdraws either.
        wallet.Balance -= amount;
        Add(wallet, at, EntryKind.Expense, amount, category, note, label);
    }

    private void Add(DemoWallet wallet, DateTimeOffset at, EntryKind kind, decimal amount, string category, string note, Guid? label)
    {
        var definition = ResolveCategory(null, category, kind);
        _entries.Add(new SpendingEntry(Guid.NewGuid(), Guid.NewGuid(), wallet.Id, at, kind, amount, wallet.Option.Currency, definition.Name, note)
        {
            CategoryId = definition.Id, LabelIds = label is { } l ? [l] : []
        });
    }

    private static decimal Money(Random random, decimal min, decimal max)
        => decimal.Round(min + (max - min) * (decimal)random.NextDouble(), 2);

    private static string Pick(Random random, params string[] values) => values[random.Next(values.Length)];

    private sealed class DemoWallet(Guid id, WalletOption option, decimal balance)
    {
        public Guid Id { get; } = id;
        public WalletOption Option { get; } = option;
        public decimal Balance { get; set; } = balance;
        public SpendingWallet ToContract(string? name) => new(Id, Option.Id, string.IsNullOrWhiteSpace(name) ? Option.Name : name, Option.Currency, Option.CurrencyId, Balance, Balance);
    }
}
