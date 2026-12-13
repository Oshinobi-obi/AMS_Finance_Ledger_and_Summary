// What Finance changed on a ledger card, kept apart from the e-PINS records (no database access here,
// LedgerData.cs loads and saves it). Only the differences are kept: the order of the rows, and for each
// changed row only what Finance typed. Everything else still follows e-PINS, so a delivery recorded after
// the card was saved appears on it by itself.
//
// After a change the whole card is priced again from top to bottom, the same way as MovingAverageLedger and
// the formulas in the Excel card: a receipt changes the unit cost, an issue goes out at the unit cost of the
// row above it, and the year's ending balance starts the next year.

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMS_Finance.Services;

/// What Finance changed on one line. An empty field follows e-PINS.
public sealed record LineEdit(DateOnly? Date = null, string? Reference = null, int? Quantity = null,
                              decimal? UnitCost = null, bool IsRemoved = false);

/// What Finance changed on one year's card. Order is every line's key from top to bottom (null: the e-PINS order).
public sealed record CardEdits
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public ImmutableList<string>? Order { get; init; }
    public ImmutableSortedDictionary<string, LineEdit> Lines { get; init; } = ImmutableSortedDictionary<string, LineEdit>.Empty;

    [JsonIgnore] public DateTime? SavedAt { get; init; }
    [JsonIgnore] public string? SavedBy { get; init; }
    [JsonIgnore] public bool IsEmpty => Order is null && Lines.IsEmpty;

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static CardEdits FromJson(string text) => JsonSerializer.Deserialize<CardEdits>(text, Json) ?? new();
}

/// An item's ledger as e-PINS has it, with Finance's changes by year.
public sealed record ItemLedger(MovingAverageLedger Epins, IReadOnlyDictionary<int, CardEdits> Edits)
{
    public static ItemLedger Empty { get; } = new(MovingAverageLedger.Build(null, []), ImmutableDictionary<int, CardEdits>.Empty);

    /// The ledger with Finance's changes: what the cards, the summaries and the Excel files show.
    public MovingAverageLedger Ledger { get; } = LedgerEdits.Apply(Epins, Edits);
}

public static class LedgerEdits
{
    public const int MaxReference = 200;
    private const int MaxQuantity = 9_999_999;
    private const decimal MaxUnitCost = 99_999_999.99m;

    private readonly record struct Balance(int Quantity, decimal UnitCost, decimal Amount);

    public static bool IsIn(LedgerRow line) => line.Kind is LedgerLine.Receipt or LedgerLine.StockIn;
    public static int QuantityOf(LedgerRow line) => IsIn(line) ? line.ReceiptQty : line.IssueQty;

    /// The e-PINS ledger with Finance's changes, by year.
    public static MovingAverageLedger Apply(MovingAverageLedger epins, IReadOnlyDictionary<int, CardEdits> cards)
    {
        if (cards.Count == 0) return epins;
        var rows = new List<LedgerRow>();
        var balance = new Balance();
        foreach (var year in epins.Rows.GroupBy(r => r.Date.Year))
        {
            // A new year's card: the unit cost starts again from the beginning balance
            balance = balance with { UnitCost = UnitCostOf(balance.Quantity, balance.Amount) };
            foreach (var line in cards.TryGetValue(year.Key, out var edits) ? Edited(year, edits) : year)
            {
                var row = Priced(line, balance);
                rows.Add(row);
                balance = new(row.BalanceQty, row.BalanceUnitCost, row.BalanceTotal);
            }
        }
        return new MovingAverageLedger(rows, MonthsOf(rows), epins.Opening, balance.Quantity, balance.UnitCost, balance.Amount);
    }

    /// A year's e-PINS lines in the card's order, the removed ones too. A line e-PINS got after the card was
    /// saved goes below every line that comes before it in e-PINS, so it doesn't change the costs above it.
    public static List<LedgerRow> Arrange(IEnumerable<LedgerRow> epinsLines, CardEdits edits)
    {
        var lines = epinsLines.ToList();
        if (edits.Order is not { } order) return lines;
        var card = order.Join(lines, key => key, line => line.Key, (_, line) => line).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (order.Contains(lines[i].Key)) continue;
            var before = lines[..i];
            card.Insert(card.FindLastIndex(before.Contains) + 1, lines[i]);
        }
        return card;
    }

    /// Leaves out what is the same as e-PINS, and lines e-PINS doesn't have anymore.
    public static CardEdits Tidy(IReadOnlyList<LedgerRow> epinsLines, CardEdits edits)
    {
        var lines = ImmutableSortedDictionary.CreateBuilder<string, LineEdit>();
        foreach (var line in epinsLines)
        {
            if (!edits.Lines.TryGetValue(line.Key, out var e)) continue;
            var kept = e with
            {
                Date = e.Date?.Month == line.Date.Month ? null : e.Date,   // the card shows only the month
                Reference = e.Reference == line.Reference ? null : e.Reference,
                Quantity = e.Quantity == QuantityOf(line) ? null : e.Quantity,
                UnitCost = !line.CostFollows && e.UnitCost == line.ReceiptUnitCost ? null : e.UnitCost,
            };
            if (kept != new LineEdit()) lines[line.Key] = kept;
        }
        var order = Arrange(epinsLines, edits).Select(l => l.Key).ToImmutableList();
        return edits with { Lines = lines.ToImmutable(), Order = order.SequenceEqual(epinsLines.Select(l => l.Key)) ? null : order };
    }

    /// What's wrong with a change, in words for Finance. Null when it's fine.
    public static string? Problem(LedgerRow line, LineEdit edit)
    {
        if (edit.Quantity is < 1) return "The quantity must be 1 or more. To take the row out of the card, use the bin.";
        if (edit.Quantity is > MaxQuantity) return $"The quantity can be at most {MaxQuantity:N0}.";
        if (edit.UnitCost is not null && line.Kind != LedgerLine.Receipt) return "Only a delivery has its own unit cost. Other rows use the moving average.";
        if (edit.UnitCost is <= 0) return "The unit cost must be more than 0.00.";
        if (edit.UnitCost is > MaxUnitCost) return $"The unit cost can be at most {MaxUnitCost:N2}.";
        if (edit.UnitCost is { } cost && cost != MovingAverageLedger.Round2(cost)) return "Use at most 2 decimal places for the unit cost.";
        if (edit.Reference is { } text && string.IsNullOrWhiteSpace(text)) return "The reference can't be empty.";
        if (edit.Reference is { Length: > MaxReference }) return $"The reference can have at most {MaxReference} characters.";
        if (edit.Date is { } date && date.Year != line.Date.Year) return "A row stays on its own year's card.";
        return null;
    }

    /// For the activity log: how the saved card differs from e-PINS.
    public static string Describe(IReadOnlyList<LedgerRow> epinsLines, CardEdits edits)
    {
        if (edits.IsEmpty) return "back to the e-PINS version";
        var changes = new List<string>();
        foreach (var line in epinsLines)
        {
            if (!edits.Lines.TryGetValue(line.Key, out var e)) continue;
            var parts = new List<string>();
            if (e.IsRemoved) parts.Add("taken out");
            if (e.Date is { } date) parts.Add($"month {date:MMMM} (e-PINS {line.Date:MMMM})");
            if (e.Reference is { } reference) parts.Add($"reference {reference}");
            if (e.Quantity is { } quantity) parts.Add($"quantity {quantity:N0} (e-PINS {QuantityOf(line):N0})");
            if (e.UnitCost is { } cost) parts.Add($"unit cost {cost:N2} (e-PINS {line.ReceiptUnitCost:N2})");
            changes.Add($"{line.Reference}: {string.Join(", ", parts)}");
        }
        if (edits.Order is not null) changes.Add("rows in a different order");
        return string.Join("; ", changes);
    }

    /// The lines that stay on the card, with Finance's values, not priced yet.
    private static IEnumerable<LedgerRow> Edited(IEnumerable<LedgerRow> epinsLines, CardEdits edits)
    {
        foreach (var line in Arrange(epinsLines, edits))
        {
            var e = edits.Lines.GetValueOrDefault(line.Key) ?? new LineEdit();
            if (e.IsRemoved) continue;
            yield return line with
            {
                Date = e.Date ?? line.Date,
                Reference = e.Reference ?? line.Reference,
                ReceiptQty = IsIn(line) ? e.Quantity ?? line.ReceiptQty : 0,
                IssueQty = IsIn(line) ? 0 : e.Quantity ?? line.IssueQty,
                ReceiptUnitCost = e.UnitCost ?? line.ReceiptUnitCost,
                CostFollows = line.CostFollows && e.UnitCost is null,
            };
        }
    }

    /// The line's costs and balance, from the balance of the row above it.
    private static LedgerRow Priced(LedgerRow line, Balance above)
    {
        if (line.Kind == LedgerLine.Beginning) return line;
        if (IsIn(line))
        {
            var unit = line.CostFollows ? above.UnitCost : line.ReceiptUnitCost;
            var received = MovingAverageLedger.Round2(line.ReceiptQty * unit);
            var (quantity, amount) = (above.Quantity + line.ReceiptQty, above.Amount + received);
            return line with
            {
                ReceiptUnitCost = unit, ReceiptTotal = received,
                BalanceQty = quantity, BalanceUnitCost = UnitCostOf(quantity, amount), BalanceTotal = amount,
            };
        }
        // Taking the last of the stock clears the whole balance amount
        var issued = line.IssueQty == above.Quantity ? above.Amount : MovingAverageLedger.Round2(line.IssueQty * above.UnitCost);
        return line with
        {
            IssueUnitCost = above.UnitCost, IssueTotal = issued,
            BalanceQty = above.Quantity - line.IssueQty, BalanceUnitCost = above.UnitCost, BalanceTotal = above.Amount - issued,
        };
    }

    /// Each month's totals by the month written on the rows, wherever they are on the card
    /// (like the SUMIFS of the Excel card's Summary sheet).
    private static List<LedgerMonth> MonthsOf(List<LedgerRow> rows)
    {
        var months = new List<LedgerMonth>();
        var begin = rows.FirstOrDefault(r => r.Kind == LedgerLine.Beginning);
        var (quantity, amount) = (begin?.BalanceQty ?? 0, begin?.BalanceTotal ?? 0);
        foreach (var month in rows.Where(r => r.Kind != LedgerLine.Beginning).GroupBy(r => (r.Date.Year, r.Date.Month)).OrderBy(g => g.Key))
        {
            var (inQty, inAmount) = (month.Sum(r => r.ReceiptQty), month.Sum(r => r.ReceiptTotal));
            var (outQty, outAmount) = (month.Sum(r => r.IssueQty), month.Sum(r => r.IssueTotal));
            quantity += inQty - outQty;
            amount += inAmount - outAmount;
            var cost = month.Last().BalanceUnitCost;
            var issueCost = month.LastOrDefault(r => r.Kind == LedgerLine.MonthIssue)?.IssueUnitCost ?? cost;
            months.Add(new LedgerMonth(month.Key.Year, month.Key.Month, inQty, inAmount, outQty, outAmount, issueCost, quantity, cost, amount));
        }
        return months;
    }

    private static decimal UnitCostOf(int quantity, decimal amount) => quantity > 0 ? MovingAverageLedger.Round2(amount / quantity) : 0;
}
