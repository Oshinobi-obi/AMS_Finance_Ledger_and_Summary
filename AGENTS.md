# e-LEDGER (AMS_Finance_Ledger_&_Summary)

The Finance Division's supply ledger cards and yearly summary: .NET 10 Blazor Web App (Interactive Server), EF Core 9 with Pomelo, MySQL 8, Bootstrap 5.3, ClosedXML. It shares one database with e-PINS (AMS admin site, `../AMS_Storage_and_Report_System`) and e-SRS (office portal, `../AMS_Shopee`).

## Default behaviour (every session, from the first reply)

1. **Plan first.** Before doing any task, post a short plan: the goal, the files to touch, the steps, and how the result will be checked. Then carry it out. Wait for a yes first only when the plan deletes data, changes the database, commits, pushes or publishes, or when the user must choose between options.
2. **Caveman on, level `full`.** Follow `.claude/skills/caveman/SKILL.md` (same copy in `.agents/skills/`) for chat replies: short fragments, no filler. `caveman lite`, `caveman ultra` and `caveman off` switch it.
   - Chat replies only. Code, code comments, text shown on the website, SQL, commit messages and documents stay in normal sentences.
   - Never drop `not`, `never` or `no`. Use full sentences for data-loss or security warnings and for steps the user must do by hand.
3. **Structured prompt reminder.** When a request is long, has several asks or contradicts itself, sort it into Goal, Deliverable, Context, Constraints and Done when before starting. Then add one line: "Tip: `.claude/prompts/write-structured-prompt.md` has a template for this." Don't add it to short, clear requests.
4. **Less code.** Use the `write-less-code` skill when writing or changing code.

## Commands (from this folder; keep the quotes, the name contains `&`)

- **Build**: `dotnet build "AMS_Finance_Ledger_&_Summary.slnx"` (must end with 0 warnings, 0 errors)
- **Run**: `dotnet run --project "AMS_Finance_Ledger_&_Summary"` (http://localhost:5200, needs the `ConnectionStrings:Default` user secret)
- **Package check**: `dotnet list "AMS_Finance_Ledger_&_Summary" package --vulnerable --include-transitive`
- **Test and lint**: none set up. Check changes by building, opening the page on desktop and phone width, and opening the exported Excel file.

## Code Style

Data access uses interpolated SQL on the shared tables, one `DbContext` per operation, and logs each change. Comments say why, in plain English.

// Data pattern (Services/LedgerData.cs):
```csharp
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
```

- The namespace and assembly are `AMS_Finance`, without the `&`, because the assembly name becomes part of a URL.
- Use `PhTime.Now` (Philippine time), never `DateTime.Now`.
- Raw SQL only through `ExecuteSqlInterpolatedAsync` or `SqlQuery` with `$"..."`, so values become parameters.
- Money is `decimal`, rounded with `MovingAverageLedger.Round2`.

## Architecture Constraints

- `Components/Pages/` -> Home (cards and summary), Items, Login, Password
- `Components/Shared/` -> pickers, previews, result pop-ups (`StaticNotice` on static pages, `StatusModal` elsewhere)
- `Services/LedgerData.cs` -> all ledger reads and writes; `Services/Security.cs` -> sign-in and sessions; `Services/LedgerExcel.cs` -> the Excel files
- `Services/MovingAverageLedger.cs` -> the cost calculation, no database access
- `Services/LedgerEdits.cs` -> the changes Finance saves on a ledger card (moved, changed or removed rows), no database access. They are kept in `finance_ledger_edits` (update 024) and only e-LEDGER reads them. Never write them to the e-PINS tables.
- `wwwroot/css/finance.css` -> all styles. There is no dark mode.

Login and Password are static pages: they have no live Blazor events, so results come from form posts and the page address.

- **Database changes**: add the next numbered script in `../AMS_Shopee/AMS_Shopee/Database/`, safe to run twice, ending with its `schema_migrations` row. No EF migrations.
- **Copied files**: `MovingAverageLedger` also exists in e-PINS, and both must give the same cost (a card Finance changed is the only exception). `SecurityHeaders`, `PasswordRules`, `SignedOutSessions` and `js/address.js` exist in all three sites. A change to one copy needs the same change in the others. Only `PasswordRules` differs a little: the longer minimum is for Super Admin and Finance accounts.
- **Content Security Policy**: no inline `<script>`, no `onclick="..."`, no CDN links. Put JavaScript in `wwwroot/js/`.

## Boundaries

- Forbidden: printing, copying or committing secrets. The connection string lives only in user secrets (this PC) and in the `ConnectionStrings__Default` environment variable of each website (server). Never put it in `appsettings.Production.json`.
- Forbidden: connecting to or changing the production database. Give the user the script to run.
- Forbidden: editing `bin/`, `obj/` and `wwwroot/lib/` (Bootstrap and icons, served locally).
- Forbidden: changing the layout of the exported ledger card without asking. It follows Finance's own template.
- This repository is public. No real names of personnel, passwords or security findings in code, docs or commits.
- Scope: edit only what the task needs. Report other problems instead of fixing them.

## Git Workflow

Work is on `master`. Commit or push only when the user asks. Message style: `e-LEDGER: short summary`, then a bullet per change.
