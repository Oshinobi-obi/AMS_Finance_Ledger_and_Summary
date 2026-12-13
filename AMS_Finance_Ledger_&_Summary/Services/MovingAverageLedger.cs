// This is the Supplies Ledger Card math (moving average method), the same way Finance keeps it in Excel.
// The same code is in e-PINS and the Finance site, so I keep both files the same (only the namespace differs).
// e-PINS uses it for the catalog price and the RSMI, Finance for the ledger card and the summaries,
// so the three always match, except on a card Finance changed (LedgerEdits.cs in e-LEDGER).
//
// How Finance's ledger card works, month by month:
//   1. Receipts first (deliveries, in date order). Each one adds its quantity and total cost, and the
//      unit cost becomes ROUND(balance amount / balance quantity, 2).
//      Returns and stock-in corrections without a cost come in at the current unit cost.
//   2. Then ONE issue line for the whole month (the RSMI of that month). It's priced at the unit cost
//      after that month's receipts: issued amount = ROUND(quantity x unit cost, 2).
//   3. Stock-out corrections go out the same way, each on its own line.
//   The unit cost only changes on receipts. The balance amount is never recomputed from the quantity.
//   Each year's card starts with the beginning balance, unit cost = ROUND(amount / quantity, 2).
//   When an issue takes the LAST of the stock, the issued amount is the whole balance amount left,
//   so the balance ends at 0.00 instead of a few centavos (Finance types it in by hand on the Excel card).
// Rounding is ROUND like Excel (0.5 goes up), not banker's rounding.

namespace AMS_Finance.Services;

/// One stock movement (stock_movements). Date is the RIS release date for issues.
public sealed record LedgerMove(DateTime Date, string Type, int Quantity, decimal? UnitCost, string? Reference, string? Remarks, long Id = 0);

/// The beginning balance Finance entered (finance_opening_balances), at the start of AsOf.
public sealed record LedgerOpening(DateOnly AsOf, int Quantity, decimal Amount);

public enum LedgerLine { Beginning, Receipt, StockIn, MonthIssue, StockOut }

/// Key names the line (the movement, or the month of the RSMI line), so Finance's changes on e-LEDGER stay with it.
/// CostFollows: stock that came in without a cost of its own, at the unit cost of the line above it.
public sealed record LedgerRow(LedgerLine Kind, DateOnly Date, string Reference,
                               int ReceiptQty, decimal ReceiptUnitCost, decimal ReceiptTotal,
                               int IssueQty, decimal IssueUnitCost, decimal IssueTotal,
                               int BalanceQty, decimal BalanceUnitCost, decimal BalanceTotal,
                               string Key = "", bool CostFollows = false);

public sealed record LedgerMonth(int Year, int Month,
                                 int ReceiptQty, decimal ReceiptAmount, int IssueQty, decimal IssueAmount,
                                 decimal IssueUnitCost, int BalanceQty, decimal BalanceUnitCost, decimal BalanceAmount);

public sealed class MovingAverageLedger
{
    public const string Receipt = "RECEIPT", Issue = "ISSUE", Return = "RETURN", OpeningStock = "OPENING",
                        AdjustIn = "ADJUSTMENT_IN", AdjustOut = "ADJUSTMENT_OUT";

    /// Every line from the start (the opening, or the first movement).
    public IReadOnlyList<LedgerRow> Rows { get; }
    public IReadOnlyList<LedgerMonth> Months { get; }
    public LedgerOpening? Opening { get; }
    /// The balance now (after every movement).
    public int Quantity { get; }
    public decimal UnitCost { get; }
    public decimal Amount { get; }

    internal MovingAverageLedger(List<LedgerRow> rows, List<LedgerMonth> months, LedgerOpening? opening, int qty, decimal cost, decimal amount)
    {
        Rows = rows; Months = months; Opening = opening; Quantity = qty; UnitCost = cost; Amount = amount;
    }

    public static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// Builds the ledger. With an opening balance, movements before its date are left out.
    public static MovingAverageLedger Build(LedgerOpening? opening, IEnumerable<LedgerMove> moves)
    {
        var rows = new List<LedgerRow>();
        var months = new List<LedgerMonth>();
        int qty = 0; decimal amount = 0, cost = 0;

        var year = opening?.AsOf.Year ?? 0;
        var list = moves.Where(m => m.Quantity > 0)
                        .Where(m => opening is null || DateOnly.FromDateTime(m.Date) >= opening.AsOf)
                        .ToList();
        if (opening is not null)
        {
            qty = opening.Quantity;
            amount = Round2(opening.Amount);
            cost = YearStartCost(qty, amount);
            rows.Add(new LedgerRow(LedgerLine.Beginning, opening.AsOf, "Beginning balance", 0, 0, 0, 0, 0, 0, qty, cost, amount));
        }

        foreach (var month in list.GroupBy(m => (m.Date.Year, m.Date.Month)).OrderBy(g => g.Key))
        {
            if (month.Key.Year != year)
            {
                // A new year's card: the unit cost starts again from the beginning balance
                cost = YearStartCost(qty, amount);
                year = month.Key.Year;
            }
            int inQty = 0, outQty = 0; decimal inAmount = 0, outAmount = 0;
            var monthStart = new DateOnly(month.Key.Year, month.Key.Month, 1);

            // 1. Receipts and other stock coming in
            foreach (var m in month.Where(m => m.Type is Receipt or Return or AdjustIn or OpeningStock).OrderBy(m => m.Date))
            {
                var isDelivery = m.Type is Receipt or OpeningStock;
                var hasCost = isDelivery && m.UnitCost is > 0;
                var unit = hasCost ? Round2(m.UnitCost!.Value) : cost;
                var total = Round2(m.Quantity * unit);
                qty += m.Quantity;
                amount += total;
                cost = qty > 0 ? Round2(amount / qty) : 0;
                inQty += m.Quantity; inAmount += total;
                rows.Add(new LedgerRow(isDelivery ? LedgerLine.Receipt : LedgerLine.StockIn, DateOnly.FromDateTime(m.Date),
                    Describe(m), m.Quantity, unit, total, 0, 0, 0, qty, cost, amount, $"M{m.Id}", !hasCost));
            }

            // 2. One line for everything issued (RSMI) this month
            var issued = month.Where(m => m.Type == Issue).Sum(m => m.Quantity);
            var monthIssueCost = cost;
            if (issued > 0)
            {
                var total = issued == qty ? amount : Round2(issued * cost);
                qty -= issued;
                amount -= total;
                outQty += issued; outAmount += total;
                rows.Add(new LedgerRow(LedgerLine.MonthIssue, monthStart, $"RSMI {monthStart:MMMM yyyy}",
                    0, 0, 0, issued, cost, total, qty, cost, amount, $"I{monthStart:yyyyMM}"));
            }

            // 3. Stock-out corrections
            foreach (var m in month.Where(m => m.Type == AdjustOut).OrderBy(m => m.Date))
            {
                var total = m.Quantity == qty ? amount : Round2(m.Quantity * cost);
                qty -= m.Quantity;
                amount -= total;
                outQty += m.Quantity; outAmount += total;
                rows.Add(new LedgerRow(LedgerLine.StockOut, DateOnly.FromDateTime(m.Date), Describe(m),
                    0, 0, 0, m.Quantity, cost, total, qty, cost, amount, $"M{m.Id}"));
            }

            months.Add(new LedgerMonth(month.Key.Year, month.Key.Month, inQty, inAmount, outQty, outAmount, monthIssueCost, qty, cost, amount));
        }
        return new MovingAverageLedger(rows, months, opening, qty, cost, amount);
    }

    /// The unit cost of everything issued in that month (what the RSMI uses).
    public decimal IssueUnitCost(int year, int month) =>
        Months.FirstOrDefault(m => m.Year == year && m.Month == month)?.IssueUnitCost ?? BalanceBefore(LastDay(year, month)).UnitCost;

    /// The balance before the movements of a day's month (like Jan 1 for the year's beginning balance).
    /// Finance's opening balance counts from its own date.
    public (int Quantity, decimal UnitCost, decimal Amount) BalanceBefore(DateOnly day)
    {
        var last = Months.LastOrDefault(m => new DateOnly(m.Year, m.Month, 1) < new DateOnly(day.Year, day.Month, 1));
        if (last is not null)
            return (last.BalanceQty, last.Year == day.Year ? last.BalanceUnitCost : YearStartCost(last.BalanceQty, last.BalanceAmount), last.BalanceAmount);
        if (Opening is not null && Opening.AsOf <= day)
            return (Opening.Quantity, YearStartCost(Opening.Quantity, Opening.Amount), Round2(Opening.Amount));
        return (0, 0, 0);
    }

    /// The beginning balance of a year's ledger card. When Finance's opening balance falls in that
    /// year, the year starts from it (AsOf says from when).
    public (int Quantity, decimal UnitCost, decimal Amount, DateOnly? AsOf) YearBeginning(int year)
    {
        if (Opening is { } o && o.AsOf.Year == year)
            return (o.Quantity, YearStartCost(o.Quantity, o.Amount), Round2(o.Amount), o.AsOf);
        var (q, c, a) = BalanceBefore(new DateOnly(year, 1, 1));
        return (q, c, a, null);
    }

    /// Lines of one year (without the beginning balance line).
    public IEnumerable<LedgerRow> RowsOf(int year) =>
        Rows.Where(r => r.Kind != LedgerLine.Beginning && r.Date.Year == year);

    public LedgerMonth MonthOf(int year, int month)
    {
        var found = Months.FirstOrDefault(m => m.Year == year && m.Month == month);
        if (found is not null) return found;
        var (q, c, a) = BalanceBefore(LastDay(year, month));   // nothing moved that month
        return new LedgerMonth(year, month, 0, 0, 0, 0, c, q, c, a);
    }

    /// True when the item has anything to show for that year.
    public bool HasActivity(int year) =>
        RowsOf(year).Any() || BalanceBefore(new DateOnly(year, 1, 1)).Quantity != 0 || (Opening is { } o && o.AsOf.Year == year);

    private static decimal YearStartCost(int quantity, decimal amount) => quantity > 0 ? Round2(Round2(amount) / quantity) : 0;
    private static DateOnly LastDay(int year, int month) => new(year, month, DateTime.DaysInMonth(year, month));

    private static string Describe(LedgerMove m) => m.Type switch
    {
        Receipt => string.IsNullOrWhiteSpace(m.Reference) ? "Delivery" : m.Reference!,
        OpeningStock => "Opening stock",
        Return => string.IsNullOrWhiteSpace(m.Reference) ? "Returned" : $"Returned, {m.Reference}",
        AdjustIn => string.IsNullOrWhiteSpace(m.Remarks) ? "Stock-in correction" : $"Stock-in correction: {m.Remarks}",
        AdjustOut => string.IsNullOrWhiteSpace(m.Remarks) ? "Stock-out correction" : $"Stock-out correction: {m.Remarks}",
        _ => m.Reference ?? m.Type,
    };
}
