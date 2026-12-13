// Reads what Finance needs from the shared database (the same data e-PINS uses):
//   the supply items, Finance's Office / Other grouping, the beginning balances Finance entered,
//   and every stock movement (deliveries, issues, returns, corrections) for the ledger cards.
// The ledger loading is the same as e-PINS's ItemCosts.LoadAsync, so the ledger card, the e-PINS
// catalog price and the RSMI use the same moving average cost. The changes Finance saves on a card
// (LedgerEdits.cs) are in their own table, and only e-LEDGER reads them.

using AMS_Finance.Data;
using Microsoft.EntityFrameworkCore;

namespace AMS_Finance.Services;

public static class FinanceGroup
{
    public const string Office = "Office", Other = "Other";
    public static string Title(string group) => group == Other ? "Other Supplies and Materials" : "Office Supplies";
    public static string? Parse(string? s) =>
        string.Equals(s, Office, StringComparison.OrdinalIgnoreCase) ? Office :
        string.Equals(s, Other, StringComparison.OrdinalIgnoreCase) ? Other : null;
}

public sealed record FinanceItem(int ItemId, string StockNo, string Name, string? Specifications, string Unit,
                                 string Group, string? Category, int StockOnHand, decimal UnitPrice, bool IsActive,
                                 string? PhotoVersion = null)
{
    /// The item's photo from the e-PINS catalog (null when it has none). The ?v= changes when the photo is
    /// replaced, so the browser can keep the photo and still get a new one.
    public string? PhotoUrl => PhotoVersion is null ? null : $"photos/{ItemId}?v={PhotoVersion}";
}

/// An item's photo, as e-PINS saved it (JPG, PNG or WebP).
public sealed record ItemPhoto(byte[] Content, string ContentType);

public sealed record OpeningInfo(DateOnly AsOf, int Quantity, decimal Amount, DateTime SetAt, string? SetBy);

/// The months a summary covers: one unbroken run, because each month's balance builds on the month before
/// (so a month in the middle can't be left out). January to December is the whole year, Finance's template.
public readonly record struct MonthSpan(int Year, int From, int To)
{
    public static MonthSpan Of(int year, int? from, int? to)
    {
        var t = Math.Clamp(to ?? 12, 1, 12);
        return new(year, Math.Clamp(from ?? 1, 1, t), t);
    }

    public static MonthSpan WholeYear(int year) => new(year, 1, 12);

    public bool IsWholeYear => From == 1 && To == 12;
    public bool Contains(int month) => month >= From && month <= To;
    public DateTime LastDay => new(Year, To, DateTime.DaysInMonth(Year, To));

    /// For file names: "2026", "as of March 2026", "November 2026" or "September to November 2026".
    public string FileWhen =>
        IsWholeYear ? $"{Year}" :
        From == 1 ? $"as of {Name(To)} {Year}" :
        From == To ? $"{Name(To)} {Year}" : $"{Name(From)} to {Name(To)} {Year}";

    /// For people: "January 1 to December 31, 2026", "November 1 to 30, 2026".
    public string Dates => $"{Name(From)} 1 to {(From == To ? "" : Name(To) + " ")}{DateTime.DaysInMonth(Year, To)}, {Year}";

    public static string Name(int month) => System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month);
}

public sealed class LedgerData(IDbContextFactory<FinanceDb> dbFactory)
{
    /// The consumable supplies (items with a property type are equipment, not supplies).
    public async Task<List<FinanceItem>> ItemsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Database.SqlQuery<ItemRow>($@"
            SELECT CAST(s.item_id AS SIGNED) AS ItemId, s.stock_no AS StockNo, s.item_name AS Name,
                   s.specifications AS Specifications, s.unit_of_measure AS Unit, s.finance_group AS FinanceGroup,
                   c.category_name AS Category, s.stock_on_hand AS StockOnHand, s.unit_price AS UnitPrice,
                   s.is_active AS IsActive, s.image_path AS ImagePath, CAST(p.item_id AS SIGNED) AS PhotoId
              FROM supply_items s
              LEFT JOIN item_categories c ON c.category_id = s.category_id
              LEFT JOIN item_images p ON p.item_id = s.item_id
             WHERE s.property_type_id IS NULL").ToListAsync(ct);
        return rows.Select(r => new FinanceItem((int)r.ItemId, r.StockNo, r.Name.Trim(), r.Specifications?.Trim(), r.Unit,
                                                FinanceGroup.Parse(r.FinanceGroup) ?? FinanceGroup.Office, r.Category,
                                                r.StockOnHand, r.UnitPrice, r.IsActive, PhotoVersion(r.PhotoId, r.ImagePath)))
                   .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.StockNo)
                   .ToList();
    }

    public async Task<FinanceItem?> ItemAsync(int itemId, CancellationToken ct = default) =>
        (await ItemsAsync(ct)).FirstOrDefault(i => i.ItemId == itemId);

    /// e-PINS keeps each catalog photo in the database (item_images), so e-LEDGER shows the same one.
    /// Null when the item has no photo, or it isn't an image type e-PINS takes.
    public async Task<ItemPhoto?> PhotoAsync(int itemId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Database.SqlQuery<PhotoRow>($@"
            SELECT content AS Content, content_type AS ContentType FROM item_images WHERE item_id = {itemId}").ToListAsync(ct);
        return rows.FirstOrDefault() is { Content.Length: > 0 } r && PhotoTypes.Contains(r.ContentType)
            ? new ItemPhoto(r.Content, r.ContentType)
            : null;
    }

    private static readonly string[] PhotoTypes = ["image/jpeg", "image/png", "image/webp", "image/gif"];

    /// The photo's version from e-PINS's address for it (/images/items/3?v=6392...), so a new photo gets a new address.
    private static string? PhotoVersion(long? photoId, string? imagePath)
    {
        if (photoId is null) return null;
        var at = imagePath?.IndexOf("v=", StringComparison.Ordinal) ?? -1;
        var version = at < 0 ? "" : imagePath![(at + 2)..].Split('&')[0];
        return version.Length is > 0 and <= 40 && version.All(char.IsAsciiLetterOrDigit) ? version : "1";
    }

    /// Ledger cards by item id, with Finance's changes. Leave itemId out to load every item.
    public async Task<Dictionary<int, ItemLedger>> LedgersAsync(int? itemId = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var epins = await EpinsLedgersAsync(db, itemId, ct);
        var edits = await EditsAsync(db, itemId, ct);
        return epins.ToDictionary(e => e.Key, e => new ItemLedger(e.Value, edits[e.Key].ToDictionary(y => y.Year, y => y.Edits)));
    }

    private static async Task<Dictionary<int, MovingAverageLedger>> EpinsLedgersAsync(FinanceDb db, int? itemId, CancellationToken ct = default)
    {
        var all = itemId is null;
        var id = itemId ?? 0;
        // Issues are dated by the RIS release date, like the RSMI.
        var moves = await db.Database.SqlQuery<MoveRow>($@"
            SELECT CAST(m.item_id AS SIGNED) AS ItemId, m.movement_type AS Type, CAST(m.quantity AS SIGNED) AS Quantity,
                   m.unit_cost AS UnitCost, m.reference_no AS Reference, m.remarks AS Remarks,
                   CASE WHEN m.movement_type = 'ISSUE' AND r.issued_at IS NOT NULL THEN r.issued_at ELSE m.created_at END AS Date,
                   CAST(m.movement_id AS SIGNED) AS MovementId
              FROM stock_movements m
              LEFT JOIN ris_transactions r ON r.ris_id = m.ris_id
             WHERE {all} OR m.item_id = {id}").ToListAsync(ct);

        var openings = await db.Database.SqlQuery<OpeningRow>($@"
            SELECT CAST(item_id AS SIGNED) AS ItemId, as_of AS AsOf, quantity AS Quantity, amount AS Amount
              FROM finance_opening_balances WHERE {all} OR item_id = {id}").ToListAsync(ct);
        var openingOf = openings.ToDictionary(o => (int)o.ItemId, o => new LedgerOpening(DateOnly.FromDateTime(o.AsOf), o.Quantity, o.Amount));

        var ids = moves.Select(m => (int)m.ItemId).Concat(openingOf.Keys).Distinct();
        var byItem = moves.ToLookup(m => (int)m.ItemId);
        return ids.ToDictionary(i => i, i => MovingAverageLedger.Build(openingOf.GetValueOrDefault(i),
            byItem[i].OrderBy(m => m.Date).ThenBy(m => m.MovementId)
                     .Select(m => new LedgerMove(m.Date, m.Type, (int)m.Quantity, m.UnitCost, m.Reference, m.Remarks, m.MovementId))));
    }

    private static async Task<ILookup<int, (int Year, CardEdits Edits)>> EditsAsync(FinanceDb db, int? itemId, CancellationToken ct)
    {
        if (!await HasEditsTableAsync(db, ct)) return Enumerable.Empty<(int, CardEdits)>().ToLookup(_ => 0);
        var all = itemId is null;
        var id = itemId ?? 0;
        var rows = await db.Database.SqlQuery<EditsRow>($@"
            SELECT CAST(e.item_id AS SIGNED) AS ItemId, CAST(e.card_year AS SIGNED) AS Year, e.edits AS Edits,
                   e.saved_at AS SavedAt, COALESCE(NULLIF(u.display_name, ''), u.full_name) AS SavedBy
              FROM finance_ledger_edits e
              LEFT JOIN users u ON u.user_id = e.saved_by
             WHERE {all} OR e.item_id = {id}").ToListAsync(ct);
        return rows.ToLookup(r => (int)r.ItemId,
                             r => ((int)r.Year, CardEdits.FromJson(r.Edits) with { SavedAt = r.SavedAt, SavedBy = r.SavedBy }));
    }

    /// False until database update 024 is run. The cards then show as e-PINS has them and can't be changed.
    public async Task<bool> CanEditCardsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await HasEditsTableAsync(db, ct);
    }

    private static async Task<bool> HasEditsTableAsync(FinanceDb db, CancellationToken ct) =>
        await db.Database.SqlQuery<long>($@"
            SELECT COUNT(*) AS Value FROM information_schema.TABLES
             WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'finance_ledger_edits'").SingleAsync(ct) > 0;

    /// Saves Finance's changes on one year's card. The e-PINS records stay as they are. With no changes left,
    /// the card follows e-PINS again. Returns an error message, or null when it's saved.
    public async Task<string?> SaveCardAsync(int itemId, int year, CardEdits card, uint userId, string? ip)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var name = await ItemNameAsync(db, itemId);
        if (name is null) return "That item doesn't exist anymore.";

        var lines = (await EpinsLedgersAsync(db, itemId)).GetValueOrDefault(itemId)?.RowsOf(year).ToList() ?? [];
        var edits = LedgerEdits.Tidy(lines, card);
        var problem = lines.Where(l => edits.Lines.ContainsKey(l.Key))
                           .Select(l => LedgerEdits.Problem(l, edits.Lines[l.Key])).FirstOrDefault(p => p is not null);
        if (problem is not null) return problem;

        // Each of these changes nothing when someone else saved the card after it was opened here
        var changed = await db.Database.ExecuteSqlInterpolatedAsync((edits.IsEmpty, card.SavedAt) switch
        {
            (true, _) => $"DELETE FROM finance_ledger_edits WHERE item_id = {itemId} AND card_year = {year} AND saved_at = {card.SavedAt}",
            (false, null) => $@"
                INSERT IGNORE INTO finance_ledger_edits (item_id, card_year, edits, saved_by, saved_at)
                VALUES ({itemId}, {year}, {edits.ToJson()}, {userId}, {PhTime.Now})",
            _ => $@"
                UPDATE finance_ledger_edits SET edits = {edits.ToJson()}, saved_by = {userId}, saved_at = {PhTime.Now}
                 WHERE item_id = {itemId} AND card_year = {year} AND saved_at = {card.SavedAt}",
        });
        if (changed == 0)
            return "Someone else saved this card after you opened it, so your changes weren't saved. Note them down, then use Undo changes to see the saved card.";

        await AuthService.LogActivityAsync(db, userId, "Finance",
            $"Saved the {year} ledger card of {name}: {LedgerEdits.Describe(lines, edits)}", ip);
        return null;
    }

    /// The rows of a group's summary: the items that had a balance or any movement in those months.
    /// (The e-PINS catalog also lists things AMS never stocks, like equipment, so those are left out.)
    public static List<(FinanceItem Item, MovingAverageLedger Ledger)> InSummary(
        IEnumerable<FinanceItem> items, IReadOnlyDictionary<int, ItemLedger> ledgers, string group, MonthSpan span) =>
        items.Where(i => i.Group == group)
             .Select(i => (Item: i, Ledger: (ledgers.GetValueOrDefault(i.ItemId) ?? ItemLedger.Empty).Ledger))
             .Where(x => HasActivity(x.Ledger, span))
             .ToList();

    /// True when the item has anything to show in those months: a balance brought in, a movement,
    /// or Finance's beginning balance.
    public static bool HasActivity(MovingAverageLedger ledger, MonthSpan span) =>
        span.From == 1
            ? ledger.BalanceBefore(new DateOnly(span.Year, 1, 1)).Quantity != 0
              || ledger.RowsOf(span.Year).Any(r => r.Date.Month <= span.To)
              || (ledger.Opening is { } o && o.AsOf.Year == span.Year && o.AsOf.Month <= span.To)
            : StartOf(ledger, span.Year, span.From).Quantity != 0
              || ledger.RowsOf(span.Year).Any(r => span.Contains(r.Date.Month))
              || (ledger.Opening is { } p && p.AsOf.Year == span.Year && span.Contains(p.AsOf.Month));

    /// The balance at the start of a month, added up the way the summary does it: the year's beginning
    /// balance plus each earlier month's receipts less its issues. So a summary from September starts
    /// exactly where the one from January is at the end of August.
    public static (int Quantity, decimal Amount) StartOf(MovingAverageLedger ledger, int year, int month)
    {
        var (quantity, _, amount, _) = ledger.YearBeginning(year);
        for (var m = 1; m < month; m++)
        {
            var mo = ledger.MonthOf(year, m);
            quantity += mo.ReceiptQty - mo.IssueQty;
            amount += mo.ReceiptAmount - mo.IssueAmount;
        }
        return (quantity, amount);
    }

    /// The last month Finance can pick for a year: this month for this year, December for past years.
    public static int LastMonth(int year) => year >= PhTime.Now.Year ? PhTime.Now.Month : 12;

    /// True when Finance should enter a beginning balance: the item is in use (it has movements or
    /// e-PINS stock) and Finance hasn't entered one yet.
    public static bool NeedsOpening(FinanceItem item, MovingAverageLedger ledger, bool hasOpening) =>
        item.IsActive && !hasOpening && (ledger.Rows.Count > 0 || item.StockOnHand > 0);

    public async Task<Dictionary<int, OpeningInfo>> OpeningsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.Database.SqlQuery<OpeningInfoRow>($@"
            SELECT CAST(o.item_id AS SIGNED) AS ItemId, o.as_of AS AsOf, o.quantity AS Quantity, o.amount AS Amount,
                   o.set_at AS SetAt, COALESCE(NULLIF(u.display_name, ''), u.full_name) AS SetBy
              FROM finance_opening_balances o
              LEFT JOIN users u ON u.user_id = o.set_by").ToListAsync(ct);
        return rows.ToDictionary(r => (int)r.ItemId, r => new OpeningInfo(DateOnly.FromDateTime(r.AsOf), r.Quantity, r.Amount, r.SetAt, r.SetBy));
    }

    public async Task SetGroupAsync(int itemId, string group, uint userId, string? ip)
    {
        if (FinanceGroup.Parse(group) is not { } g) throw new ArgumentException("Unknown group.", nameof(group));
        await using var db = await dbFactory.CreateDbContextAsync();
        var name = await ItemNameAsync(db, itemId);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE supply_items SET finance_group = {g} WHERE item_id = {itemId} AND finance_group <> {g}");
        if (changed > 0)
            await AuthService.LogActivityAsync(db, userId, "Finance", $"Put {name} under {FinanceGroup.Title(g)}", ip);
    }

    /// Saves the beginning balance of an item. Returns an error message, or null when it's saved.
    public async Task<string?> SetOpeningAsync(int itemId, DateOnly asOf, int quantity, decimal amount, uint userId, string? ip)
    {
        if (quantity < 0) return "The quantity can't be below 0.";
        if (amount < 0) return "The amount can't be below 0.";
        if (quantity == 0 && amount != 0) return "With a quantity of 0 the amount must be 0.00 too.";
        if (quantity > 0 && amount == 0) return "Enter the amount (total cost) of the beginning balance.";
        if (amount != MovingAverageLedger.Round2(amount)) return "Use at most 2 decimal places for the amount.";
        if (asOf.Year < 2000 || asOf > DateOnly.FromDateTime(PhTime.Now).AddYears(1)) return "Check the date.";

        await using var db = await dbFactory.CreateDbContextAsync();
        var name = await ItemNameAsync(db, itemId);
        if (name is null) return "That item doesn't exist anymore.";
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO finance_opening_balances (item_id, as_of, quantity, amount, set_by, set_at)
            VALUES ({itemId}, {asOf.ToDateTime(TimeOnly.MinValue)}, {quantity}, {amount}, {userId}, {PhTime.Now})
            ON DUPLICATE KEY UPDATE as_of = VALUES(as_of), quantity = VALUES(quantity), amount = VALUES(amount),
                                    set_by = VALUES(set_by), set_at = VALUES(set_at)");
        await AuthService.LogActivityAsync(db, userId, "Finance",
            $"Set the beginning balance of {name}: {quantity:N0} for {amount:N2} as of {asOf:MMM d, yyyy}", ip);
        return null;
    }

    public async Task ClearOpeningAsync(int itemId, uint userId, string? ip)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var name = await ItemNameAsync(db, itemId);
        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM finance_opening_balances WHERE item_id = {itemId}");
        if (removed > 0)
            await AuthService.LogActivityAsync(db, userId, "Finance", $"Removed the beginning balance of {name}", ip);
    }

    /// False until database update 022 is run (the Finance columns and tables aren't there yet).
    public async Task<bool> SchemaReadyAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await db.Database.SqlQuery<long>($@"
            SELECT COUNT(*) AS Value FROM information_schema.COLUMNS
             WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'supply_items' AND COLUMN_NAME = 'finance_group'").SingleAsync(ct);
        return found > 0;
    }

    private static async Task<string?> ItemNameAsync(FinanceDb db, int itemId) =>
        await db.Database.SqlQuery<string>($"SELECT item_name AS Value FROM supply_items WHERE item_id = {itemId}").FirstOrDefaultAsync();

    private sealed class ItemRow
    {
        public long ItemId { get; set; }
        public string StockNo { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Specifications { get; set; }
        public string Unit { get; set; } = "";
        public string? FinanceGroup { get; set; }
        public string? Category { get; set; }
        public int StockOnHand { get; set; }
        public decimal UnitPrice { get; set; }
        public bool IsActive { get; set; }
        public string? ImagePath { get; set; }
        public long? PhotoId { get; set; }
    }

    private sealed class PhotoRow
    {
        public byte[] Content { get; set; } = [];
        public string ContentType { get; set; } = "";
    }

    private sealed class MoveRow
    {
        public long ItemId { get; set; }
        public string Type { get; set; } = "";
        public long Quantity { get; set; }
        public decimal? UnitCost { get; set; }
        public string? Reference { get; set; }
        public string? Remarks { get; set; }
        public DateTime Date { get; set; }
        public long MovementId { get; set; }
    }

    private sealed class EditsRow
    {
        public long ItemId { get; set; }
        public long Year { get; set; }
        public string Edits { get; set; } = "";
        public DateTime SavedAt { get; set; }
        public string? SavedBy { get; set; }
    }

    private sealed class OpeningRow
    {
        public long ItemId { get; set; }
        public DateTime AsOf { get; set; }
        public int Quantity { get; set; }
        public decimal Amount { get; set; }
    }

    private sealed class OpeningInfoRow
    {
        public long ItemId { get; set; }
        public DateTime AsOf { get; set; }
        public int Quantity { get; set; }
        public decimal Amount { get; set; }
        public DateTime SetAt { get; set; }
        public string? SetBy { get; set; }
    }
}
