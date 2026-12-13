// Makes the Excel files Finance asked for, laid out like Finance's own templates (2025 SLC):
//   Ledger card     "Battery Double A.xlsx": the Supplies Ledger Card sheet plus its "Summary" sheet.
//   Group summaries "SUMMARY - Office Supplies Inventory 2026.xlsx" and
//                   "SUMMARY - Other Supplies Materials Inventory 2026.xlsx".
// The ledger card keeps Finance's formulas (unit cost, issued amount, running balance), so Finance can
// still correct a line by hand and the rest of the card follows. The quantities, receipt costs and
// beginning balances come from e-PINS, priced with MovingAverageLedger, so the numbers are the same as
// the RSMI and the e-PINS catalog price, except on the cards Finance changed on e-LEDGER (LedgerEdits).

using ClosedXML.Excel;
using ClosedXML.Excel.Drawings;

namespace AMS_Finance.Services;

public static class LedgerExcel
{
    private const string Count = "#,##0";
    private const string CountRed = "#,##0_ ;[Red]\\-#,##0\\ ";
    private const string Amount = "#,##0.00";
    private const string Money = "#,##0.00_ ;[Red]\\-#,##0.00\\ ";
    private const string MonthYear = "mmmm\\ yyyy";
    private const int MaxRow = 1048576;

    // Finance's template colors (Office theme: Text 1, Green / Blue / Orange / Gold accents)
    private static readonly XLColor Black = XLColor.FromHtml("#000000");
    private static readonly XLColor GreenDark = XLColor.FromHtml("#375623"), GreenLight = XLColor.FromHtml("#C6E0B4"), GreenMid = XLColor.FromHtml("#A9D08E");
    private static readonly XLColor BlueDark = XLColor.FromHtml("#1F4E78"), BlueLight = XLColor.FromHtml("#BDD7EE"), BlueMid = XLColor.FromHtml("#9BC2E6");
    private static readonly XLColor OrangeDark = XLColor.FromHtml("#833C0C"), OrangeMid = XLColor.FromHtml("#F4B084");
    private static readonly XLColor Orange = XLColor.FromHtml("#ED7D31"), OrangePale = XLColor.FromHtml("#FCE4D6");
    private static readonly XLColor Gold = XLColor.FromHtml("#FFE699"), Yellow = XLColor.FromHtml("#FFFF00"), Lime = XLColor.FromHtml("#92D050");
    private static readonly XLColor Note = XLColor.FromHtml("#595959");

    // ---------------------------------------------------------------- Ledger card (one item)

    public static string LedgerFileName(FinanceItem item, int year) => $"{SafeFileName(item.Name)} {year}.xlsx";

    public static byte[] LedgerCard(FinanceItem item, ItemLedger ledger, int year)
    {
        using var wb = new XLWorkbook();
        var sheet = SheetName(item.Name);
        var ws = wb.AddWorksheet(sheet);
        var last = WriteLedgerSheet(ws, item, ledger.Ledger, year);
        // Column C, not B: the Summary sheet's SUMIFS reads column B down to the last row of the sheet
        Footnote(ws.Cell(last + 2, 3), ledger.Edits.ContainsKey(year)
            ? "Made by e-LEDGER from e-PINS stock records, with changes by Finance" : "Made by e-LEDGER from e-PINS stock records");
        WriteItemSummary(wb.AddWorksheet("Summary"), sheet, year, last);
        return Save(wb);
    }

    /// Writes the Supplies Ledger Card. Returns the last row of the card.
    private static int WriteLedgerSheet(IXLWorksheet ws, FinanceItem item, MovingAverageLedger ledger, int year)
    {
        ws.Style.Font.FontName = "Cambria";
        ws.Style.Font.FontSize = 11;
        ws.ShowGridLines = false;
        SetWidths(ws, ("A", 1.43), ("B", 20.57), ("C", 29.14), ("D", 9.86), ("E", 10.14), ("F", 13.71),
                      ("G", 10.14), ("H", 10.14), ("I", 13.86), ("J", 9.71), ("K", 10.14), ("L", 16.0));

        var title = ws.Range("B4:L4").Merge();
        title.Value = "SUPPLIES LEDGER CARD";
        title.Style.Font.SetBold().Font.SetFontSize(18).Font.SetFontColor(XLColor.Red)
             .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        var dept = ws.Range("B5:L5").Merge();
        dept.Value = "Department of Education - NCR";
        dept.Style.Font.SetBold().Font.SetFontSize(14)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Alignment.SetVertical(XLAlignmentVerticalValues.Center);

        Detail(ws, 7, "Stock No.:", item.StockNo);
        Detail(ws, 8, "Item:", item.Name);
        Detail(ws, 9, "Description:", item.Specifications ?? "");
        Detail(ws, 11, "Unit of Measurement:", item.Unit);
        foreach (var row in new[] { 7, 8, 9, 11 }) ws.Row(row).Height = 15.75;
        ws.Row(12).Height = 5.25;
        AddSeal(ws);

        ws.Range("J10:L10").Style.Fill.BackgroundColor = Yellow;
        ws.Cell("L10").Value = "**update unit cost for every RECEIPT";
        ws.Cell("L10").Style.Font.SetBold().Font.SetItalic().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        ws.Cell("L11").Value = "* Moving Average Method";
        ws.Cell("L11").Style.Font.SetItalic().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);

        // Column headings (rows 13-14)
        Heading(ws.Range("B13:B14"), "DATE", Black, XLColor.White);
        Heading(ws.Range("C13:C14"), "REFERENCE", Black, XLColor.White);
        Heading(ws.Range("D13:F13"), "RECEIPT", GreenDark, XLColor.White);
        Heading(ws.Range("G13:I13"), "ISSUED", BlueDark, XLColor.White);
        Heading(ws.Range("J13:L13"), "BALANCE", OrangeDark, XLColor.White);
        var sub = new[] { "Quantity", "Unit Cost", "Total Cost" };
        for (var i = 0; i < 3; i++)
        {
            Heading(ws.Range(14, 4 + i, 14, 4 + i), sub[i], GreenLight, XLColor.Black);
            Heading(ws.Range(14, 7 + i, 14, 7 + i), sub[i], BlueLight, XLColor.Black);
            Heading(ws.Range(14, 10 + i, 14, 10 + i), sub[i], OrangeMid, XLColor.Black);
        }
        var head = ws.Range("B13:L14");
        head.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Medium);
        foreach (var col in new[] { "C", "F", "I" }) ws.Range($"{col}13:{col}14").Style.Border.RightBorder = XLBorderStyleValues.Medium;

        // Beginning balance (row 15)
        var (bq, _, ba, asOf) = ledger.YearBeginning(year);
        var b15 = ws.Cell("B15");
        b15.Value = asOf is { } d && (d.Month, d.Day) != (1, 1) ? $"Beginning Balance, {d:MMM d, yyyy}" : $"Beginning Balance {year}";
        b15.Style.Font.SetItalic().Font.SetFontSize(10).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Cell("J15").Value = bq;
        ws.Cell("K15").FormulaA1 = "IF(J15>0,ROUND(L15/J15,2),0)";
        ws.Cell("L15").Value = (double)ba;

        // One line per receipt / correction, one line per month for the RSMI issues
        var r = 15;
        foreach (var line in ledger.RowsOf(year))
        {
            r++;
            var p = r - 1;
            // The date as Excel's day number (what a date is inside Excel), so the Summary sheet's
            // SUMIFS can be calculated before saving. It still shows as "August 2025".
            ws.Cell(r, 2).Value = line.Date.ToDateTime(TimeOnly.MinValue).ToOADate();
            ws.Cell(r, 3).Value = line.Reference;
            ws.Cell(r, 3).Style.Font.FontSize = 10;
            switch (line.Kind)
            {
                case LedgerLine.Receipt:
                    ws.Cell(r, 4).Value = line.ReceiptQty;
                    ws.Cell(r, 5).Value = (double)line.ReceiptUnitCost;
                    break;
                case LedgerLine.StockIn:   // returns and stock-in corrections come in at the current unit cost
                    ws.Cell(r, 4).Value = line.ReceiptQty;
                    ws.Cell(r, 5).FormulaA1 = $"K{p}";
                    break;
                default:                   // RSMI issues and stock-out corrections
                    ws.Cell(r, 7).Value = line.IssueQty;
                    break;
            }
            var isIn = line.Kind is LedgerLine.Receipt or LedgerLine.StockIn;
            if (isIn) ws.Cell(r, 6).FormulaA1 = $"ROUND(D{r}*E{r},2)";
            ws.Cell(r, 8).FormulaA1 = $"ROUND(IF(G{r}>0,K{p},0),2)";
            // Taking the last of the stock clears the whole balance amount (no leftover centavos)
            ws.Cell(r, 9).FormulaA1 = $"IF(AND(G{r}>0,J{r}=0),L{p},ROUND((G{r}*H{r}),2))";
            ws.Cell(r, 10).FormulaA1 = $"J{p}+D{r}-G{r}";
            ws.Cell(r, 11).FormulaA1 = isIn ? $"IF(J{r}>0,ROUND(L{r}/J{r},2),0)" : $"ROUND(K{p},2)";
            ws.Cell(r, 12).FormulaA1 = $"L{p}+F{r}-I{r}";
        }

        // Formats and lines of the card body
        var body = ws.Range(15, 2, r, 12);
        body.Style.Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetOutsideBorder(XLBorderStyleValues.Medium);
        ws.Range(15, 2, 15, 12).Style.Border.TopBorder = XLBorderStyleValues.Thin;
        foreach (var col in new[] { 3, 6, 9 }) ws.Range(15, col, r, col).Style.Border.RightBorder = XLBorderStyleValues.Medium;
        ws.Range(16, 2, r, 2).Style.NumberFormat.SetFormat(MonthYear).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        foreach (var col in new[] { 4, 7, 10 }) ws.Range(15, col, r, col).Style.NumberFormat.SetFormat(Count).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        foreach (var col in new[] { 5, 8 }) ws.Range(15, col, r, col).Style.NumberFormat.SetFormat(Amount).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        foreach (var col in new[] { 6, 9 }) ws.Range(15, col, r, col).Style.NumberFormat.Format = Amount;
        ws.Range(15, 11, r, 11).Style.NumberFormat.SetFormat(Money).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range(15, 12, r, 12).Style.NumberFormat.Format = Money;
        // Like the template: the Issued unit cost and total of a receipt line are 0, shown in white so they look empty
        ws.Range(16, 8, Math.Max(r, 16), 9).AddConditionalFormat().WhenEquals(0).Font.SetFontColor(XLColor.White);

        ws.SheetView.FreezeRows(14);
        PrintSetup(ws, landscape: false, fitWidth: true);
        ws.PageSetup.SetRowsToRepeatAtTop(13, 14);
        return r;
    }

    /// The DepEd NCR seal above the title, where Finance's template has it (F1, 1.14 cm, moves with the cells).
    private static void AddSeal(IXLWorksheet ws)
    {
        using var seal = typeof(LedgerExcel).Assembly.GetManifestResourceStream("AMS_Finance.Seal.png");
        if (seal is null) return;
        using var copy = new MemoryStream();
        seal.CopyTo(copy);
        copy.Position = 0;
        ws.AddPicture(copy, XLPictureFormat.Png, "DepEd NCR seal")
          .WithPlacement(XLPicturePlacement.Move)
          .MoveTo(ws.Cell("F1"), 23, 6)
          .WithSize(43, 43);
    }

    private static void Detail(IXLWorksheet ws, int row, string label, string value)
    {
        ws.Cell(row, 2).Value = label;
        var c = ws.Cell(row, 3);
        c.Value = value;
        c.Style.Font.SetBold().Font.SetFontSize(12).Fill.SetBackgroundColor(Gold)
               .Border.SetBottomBorder(XLBorderStyleValues.Thin).Border.SetTopBorder(row is 8 or 9 ? XLBorderStyleValues.Thin : XLBorderStyleValues.None)
               .Alignment.SetHorizontal(value.Length > 30 ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Center);
    }

    /// The "Summary" sheet of a ledger card: received, issued and balance per month, from the card itself.
    private static void WriteItemSummary(IXLWorksheet ws, string sheet, int year, int lastRow)
    {
        ws.Style.Font.FontName = "Cambria";
        ws.Style.Font.FontSize = 11;
        ws.ShowGridLines = false;
        SetWidths(ws, ("A", 27.14), ("B", 10.57), ("C", 12.57), ("D", 10.57), ("E", 12.57), ("F", 10.57), ("G", 10.57), ("H", 12.57));
        var s = $"'{sheet.Replace("'", "''")}'!";

        ws.Row(1).Height = 20.25;
        ws.Cell("A1").FormulaA1 = $"{s}C8";
        ws.Cell("A1").Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(XLColor.Red);

        Heading(ws.Range("A3:A4"), "DESCRIPTION", Black, XLColor.White);
        Heading(ws.Range("B3:C3"), "RECEIVED", GreenDark, XLColor.White);
        Heading(ws.Range("D3:E3"), "ISSUED", BlueDark, XLColor.White);
        Heading(ws.Range("F3:H3"), "BALANCE", OrangeDark, XLColor.White);
        string[] sub = ["Qty", "Amount", "Qty", "Amount", "Qty", "Unit Cost", "Amount"];
        XLColor[] fill = [GreenMid, GreenMid, BlueMid, BlueMid, OrangeMid, OrangeMid, OrangeMid];
        for (var i = 0; i < sub.Length; i++) Heading(ws.Range(4, 2 + i, 4, 2 + i), sub[i], fill[i], XLColor.Black);

        ws.Cell("A5").Value = $"Beginning Inventory, {year}";
        ws.Cell("A5").Style.Font.Italic = true;
        ws.Cell("F5").FormulaA1 = $"{s}J15";
        ws.Cell("G5").FormulaA1 = $"{s}K15";
        ws.Cell("H5").FormulaA1 = $"{s}L15";

        string Range(string col) => $"{s}${col}$15:${col}${MaxRow}";
        for (var m = 1; m <= 12; m++)
        {
            var r = 5 + m;
            var next = new DateOnly(year, m, 1).AddMonths(1);
            var when = $"{Range("B")},\">=\"&DATE({year},{m},1),{Range("B")},\"<\"&DATE({next.Year},{next.Month},1)";
            ws.Cell(r, 1).Value = new DateTime(year, m, 1).ToString("MMMM");
            ws.Cell(r, 2).FormulaA1 = $"SUMIFS({Range("D")},{when})";
            ws.Cell(r, 3).FormulaA1 = $"ROUND(SUMIFS({Range("F")},{when}),2)";
            ws.Cell(r, 4).FormulaA1 = $"SUMIFS({Range("G")},{when})";
            ws.Cell(r, 5).FormulaA1 = $"ROUND(SUMIFS({Range("I")},{when}),2)";
            ws.Cell(r, 6).FormulaA1 = $"F{r - 1}+B{r}-D{r}";
            ws.Cell(r, 7).FormulaA1 = $"IF(F{r}>0,ROUND(H{r}/F{r},2),0)";
            ws.Cell(r, 8).FormulaA1 = $"H{r - 1}+C{r}-E{r}";
        }
        var grid = ws.Range("A3:H17");
        grid.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        ws.Range("A6:A17").Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left).Alignment.SetVertical(XLAlignmentVerticalValues.Center);

        ws.Cell("A18").Value = $"Ending Balance for the year {year}";
        ws.Cell("F18").FormulaA1 = "F17";
        ws.Cell("G18").FormulaA1 = "G17";
        ws.Cell("H18").FormulaA1 = "H17";
        ws.Range("A18:H18").Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin).Border.SetBottomBorder(XLBorderStyleValues.Double);

        foreach (var col in new[] { "B", "D", "F" }) ws.Range($"{col}5:{col}18").Style.NumberFormat.SetFormat(CountRed).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        foreach (var col in new[] { "C", "E" }) ws.Range($"{col}5:{col}18").Style.NumberFormat.SetFormat(Money).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("G5:G18").Style.NumberFormat.SetFormat(Amount).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range("H5:H18").Style.NumberFormat.Format = Money;
        PrintSetup(ws, landscape: false, fitWidth: true);
    }

    // ---------------------------------------------------------------- Office / Other summary

    /// The whole year keeps the template's name; other months say which ("as of March 2026", "November 2026",
    /// "September to November 2026").
    public static string SummaryFileName(string group, MonthSpan span) =>
        group == FinanceGroup.Other ? $"SUMMARY - Other Supplies Materials Inventory {span.FileWhen}.xlsx"
                                    : $"SUMMARY - Office Supplies Inventory {span.FileWhen}.xlsx";

    /// Short month names on the Beginning Inventory heading, the way the template writes "Jan. 01".
    private static readonly string[] Abbrev = ["Jan.", "Feb.", "Mar.", "Apr.", "May", "June", "July", "Aug.", "Sept.", "Oct.", "Nov.", "Dec."];

    /// The summary of the months Finance ticked. January to December is the template's whole year. The
    /// Beginning Inventory columns hold the balance at the start of the first month, then each month has its
    /// Receipt and Issued columns, so BALANCE is the balance at the end of the last month.
    public static byte[] GroupSummary(string group, MonthSpan span, IReadOnlyList<(FinanceItem Item, MovingAverageLedger Ledger)> items)
    {
        var year = span.Year;
        var months = span.To - span.From + 1;
        var lastCol = MonthColumn(months) + 3;   // BC for a whole year
        using var wb = new XLWorkbook();
        var other = group == FinanceGroup.Other;
        var ws = wb.AddWorksheet(other ? "OTHER SUPPLIES AND MAT. INVTRY." : "OFFICE SUPPLIES INVENTORY");
        ws.Style.Font.FontName = "Cambria";
        ws.Style.Font.FontSize = 11;
        ws.ShowGridLines = false;

        SetWidths(ws, ("A", 1.43), ("B", 35.71), ("C", 16.86), ("D", 13.57), ("E", 19.71), ("F", 13.14), ("G", 13.29));
        for (var c = 8; c <= lastCol; c += 2)
        {
            Width(ws.Column(c), 9.14);
            Width(ws.Column(c + 1), 13.0);
        }
        ws.Row(1).Height = 6.75;
        ws.Row(2).Height = 22.5;
        ws.Row(3).Height = 18;

        ws.Cell("B2").Value = other ? "OTHER SUPPLIES AND MATERIALS INVENTORY" : "OFFICE SUPPLIES INVENTORY";
        ws.Cell("B2").Style.Font.SetBold().Font.SetFontSize(18);
        ws.Cell("B3").Value = "Department of Education - NCR ROP";
        ws.Cell("B3").Style.Font.FontSize = 14;
        if (!span.IsWholeYear)
        {
            ws.Cell("B4").Value = span.From == 1 ? $"As of {span.LastDay:MMMM d, yyyy}" : span.Dates;
            ws.Cell("B4").Style.Font.SetBold().Font.SetFontSize(12).Font.SetFontColor(Note);
        }

        // Headings (rows 5-7)
        var items5 = ws.Range("B5:B7").Merge();
        items5.Value = "ITEMS";
        items5.Style.Font.SetBold().Font.SetFontSize(14);
        Center(items5);
        var bal = ws.Range("C5:E6").Merge();
        bal.Value = "BALANCE";
        bal.Style.Font.SetBold().Font.SetFontSize(16).Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(Orange);
        Center(bal);
        var begin = ws.Range("F5:G6").Merge();
        begin.Value = $"Beginning Inventory, {Abbrev[span.From - 1]} 01, {year}";
        begin.Style.Font.SetBold().Font.SetFontSize(10).Alignment.SetWrapText();
        Center(begin);
        for (var m = span.From; m <= span.To; m++)
        {
            var c = MonthColumn(m - span.From + 1);
            var head = ws.Range(5, c, 5, c + 3).Merge();
            head.Value = new DateTime(year, m, 1);
            head.Style.Font.SetBold().NumberFormat.SetFormat(MonthYear);
            Center(head);
            var receipt = ws.Range(6, c, 6, c + 1).Merge();
            receipt.Value = "Receipt";
            Center(receipt);
            var issued = ws.Range(6, c + 2, 6, c + 3).Merge();
            issued.Value = "Issued";
            Center(issued);
        }
        string[] main = ["Quantity", "Unit Price", "Amount"];
        for (var i = 0; i < 3; i++)
        {
            var cell = ws.Cell(7, 3 + i);
            cell.Value = main[i];
            cell.Style.Font.SetBold().Font.SetItalic().Fill.SetBackgroundColor(OrangePale);
        }
        for (var c = 6; c <= lastCol; c += 2)
        {
            ws.Cell(7, c).Value = "Qty";
            ws.Cell(7, c + 1).Value = "Amount";
        }
        var heading = ws.Range(5, 2, 7, lastCol);
        heading.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        Center(ws.Range(7, 3, 7, lastCol));

        // One row per item
        var first = 8;
        var r = first - 1;
        foreach (var (item, ledger) in items)
        {
            r++;
            ws.Cell(r, 2).Value = item.Name;
            var (bq, ba) = LedgerData.StartOf(ledger, year, span.From);
            ws.Cell(r, 6).Value = bq;
            ws.Cell(r, 7).Value = (double)ba;
            for (var m = span.From; m <= span.To; m++)
            {
                var c = MonthColumn(m - span.From + 1);
                var mo = ledger.MonthOf(year, m);
                ws.Cell(r, c).Value = mo.ReceiptQty;
                ws.Cell(r, c + 1).Value = (double)mo.ReceiptAmount;
                ws.Cell(r, c + 2).Value = mo.IssueQty;
                ws.Cell(r, c + 3).Value = (double)mo.IssueAmount;
            }
            ws.Cell(r, 3).FormulaA1 = BalanceFormula(r, quantity: true, months);
            ws.Cell(r, 4).FormulaA1 = $"IF(C{r}=0,0,E{r}/C{r})";
            ws.Cell(r, 5).FormulaA1 = BalanceFormula(r, quantity: false, months);
        }
        var last = Math.Max(r, first);   // keeps the layout when the group has no items yet
        var rows = ws.Range(first, 2, last, lastCol);
        rows.Style.Font.FontName = "Century Gothic";
        rows.Style.Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetOutsideBorder(XLBorderStyleValues.Hair);
        ws.Range(first, 2, first, lastCol).Style.Border.TopBorder = XLBorderStyleValues.Thin;
        for (var c = 3; c <= lastCol; c++)
        {
            var isQty = c == 3 || (c >= 6 && c % 2 == 0);
            var col = ws.Range(first, c, last + 1, c).Style;
            if (isQty) col.NumberFormat.SetFormat(CountRed).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Alignment.SetVertical(XLAlignmentVerticalValues.Center);
            else col.NumberFormat.Format = Money;
        }
        for (var i = first; i <= last; i++) ws.Row(i).Height = 16.5;

        // TOTAL, the General Ledger balance Finance types in, and the difference
        var t = last + 1;
        ws.Cell(t, 2).Value = "TOTAL";
        ws.Cell(t, 5).FormulaA1 = $"SUM(E{first}:E{last})";
        ws.Cell(t, 7).FormulaA1 = $"SUM(G{first}:G{last})";
        var total = ws.Range(t, 2, t, lastCol);
        total.Style.Font.SetFontName("Century Gothic").Font.SetBold()
             .Border.SetTopBorder(XLBorderStyleValues.Hair).Border.SetBottomBorder(XLBorderStyleValues.Double);
        ws.Cell(t, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ws.Cell(t, 5).Style.Font.FontSize = 12;
        ws.Cell(t, 7).Style.Fill.BackgroundColor = Lime;

        var gl = t + 1;
        ws.Cell(gl, 2).Value = "Balance per General Ledger (type it in)";
        ws.Cell(gl, 2).Style.Font.Italic = true;
        ws.Cell(gl, 5).Style.Fill.SetBackgroundColor(Yellow).NumberFormat.SetFormat(Money);
        ws.Cell(gl + 1, 2).Value = "Difference";
        ws.Cell(gl + 1, 2).Style.Font.Italic = true;
        ws.Cell(gl + 1, 5).FormulaA1 = $"IF(E{gl}=\"\",\"\",E{t}-E{gl})";
        ws.Cell(gl + 1, 5).Style.NumberFormat.Format = "_-* #,##0.00_-;\\-* #,##0.00_-;_-* \"-\"??_-;_-@_-";
        Footnote(ws.Cell(gl + 3, 2), "Made by e-LEDGER from e-PINS stock records and Finance's ledger cards");

        ws.SheetView.Freeze(7, 5);
        PrintSetup(ws, landscape: false, fitWidth: false);
        return Save(wb);
    }

    /// Receipt quantity column of the nth month shown (H for the first, then every 4 columns, up to AZ for the 12th).
    private static int MonthColumn(int nth) => 8 + (nth - 1) * 4;

    /// =F8+H8-J8+L8-N8+...+AZ8-BB8 (quantity) or =G8+I8-K8+...+BA8-BC8 (amount), like the template,
    /// over the months shown.
    private static string BalanceFormula(int row, bool quantity, int months)
    {
        var start = quantity ? 6 : 7;
        var parts = new System.Text.StringBuilder(Col(start) + row);
        for (var m = 1; m <= months; m++)
        {
            var c = MonthColumn(m) + (quantity ? 0 : 1);
            parts.Append('+').Append(Col(c)).Append(row).Append('-').Append(Col(c + 2)).Append(row);
        }
        return parts.ToString();
    }

    // ---------------------------------------------------------------- helpers

    private static string Col(int c) => XLHelper.GetColumnLetterFromNumber(c);

    private static void SetWidths(IXLWorksheet ws, params (string Col, double Width)[] widths)
    {
        foreach (var (col, width) in widths) Width(ws.Column(col), width);
    }

    /// ClosedXML adds Excel's 0.71 character padding when it saves a width, so I take it off here
    /// to get the template's widths in Excel.
    private static void Width(IXLColumn column, double width) => column.Width = Math.Max(0, width - 0.71);

    private static void Heading(IXLRange range, string text, XLColor fill, XLColor font)
    {
        if (range.RowCount() > 1 || range.ColumnCount() > 1) range.Merge();
        range.FirstCell().Value = text;
        range.Style.Font.SetBold().Font.SetFontColor(font).Fill.SetBackgroundColor(fill);
        Center(range);
    }

    private static void Center(IXLRange range) =>
        range.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Alignment.SetVertical(XLAlignmentVerticalValues.Center);

    private static void Footnote(IXLCell cell, string text)
    {
        cell.Value = $"{text}, {PhTime.Now:MMMM d, yyyy h:mm tt}.";
        cell.Style.Font.SetItalic().Font.SetFontSize(9).Font.SetFontColor(Note);
    }

    private static void PrintSetup(IXLWorksheet ws, bool landscape, bool fitWidth)
    {
        ws.PageSetup.PageOrientation = landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.Margins.SetLeft(0.7).SetRight(0.7).SetTop(0.75).SetBottom(0.75).SetHeader(0.3).SetFooter(0.3);
        if (fitWidth) ws.PageSetup.FitToPages(1, 0);
    }

    private static byte[] Save(XLWorkbook wb)
    {
        // Save the computed values with the formulas, so the numbers show even in Protected View
        // (downloaded files) and in viewers that don't calculate. Excel recalculates them on edit.
        using var ms = new MemoryStream();
        try
        {
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        }
        catch (Exception)
        {
            // If a value can't be computed here, Excel computes everything when the file opens
            ms.SetLength(0);
            wb.FullCalculationOnLoad = true;
            wb.SaveAs(ms);
        }
        return ms.ToArray();
    }

    /// Excel sheet names: at most 31 characters, none of : \ / ? * [ ]
    public static string SheetName(string name)
    {
        var clean = new string(name.Select(ch => ch is ':' or '\\' or '/' or '?' or '*' or '[' or ']' ? ' ' : ch).ToArray()).Trim().Trim('\'');
        if (clean.Length == 0) clean = "Ledger Card";
        if (clean.Equals("Summary", StringComparison.OrdinalIgnoreCase)) clean = "Ledger Card";
        return clean.Length <= 31 ? clean : clean[..31].TrimEnd();
    }

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(ch => bad.Contains(ch) || ch is '"' or '%' or '#' ? ' ' : ch).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Ledger Card" : clean.Length <= 80 ? clean : clean[..80].TrimEnd();
    }
}
