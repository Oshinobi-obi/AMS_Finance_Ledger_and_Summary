<p align="center">
  <img src="docs/banner.svg" width="100%" alt="e-LEDGER: Supplies Ledger Cards for DepEd NCR Finance">
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Blazor Server" src="https://img.shields.io/badge/Blazor-Interactive%20Server-512BD4?logo=blazor&logoColor=white">
  <img alt="MySQL 8" src="https://img.shields.io/badge/MySQL-8.0-00007F?logo=mysql&logoColor=white">
  <img alt="EF Core 9" src="https://img.shields.io/badge/EF%20Core-9%20(Pomelo)-0B2FA8">
  <img alt="ClosedXML" src="https://img.shields.io/badge/Excel-ClosedXML-217346?logo=microsoftexcel&logoColor=white">
  <img alt="Internal use" src="https://img.shields.io/badge/use-DepEd%20NCR%20internal-FDB515">
</p>

<p align="center">
  <b>The Finance Division's side of the DepEd NCR supply system.</b><br>
  Every supply item gets its Supplies Ledger Card, priced by moving average from the stock records of e-PINS,
  ready to check on screen, correct, and download as Excel.
</p>

<p align="center">
  <a href="https://github.com/Oshinobi-obi/AMS_Storage_and_Report_System">e-PINS (AMS admin site)</a> ·
  <a href="https://github.com/Oshinobi-obi/AMS_Shopee">e-SRS (office portal)</a> ·
  <a href="#getting-started">Run it locally</a>
</p>

---

## What Finance can do

| | |
|---|---|
| **Supplies Ledger Card** | Pick an item and a year. The card appears on screen exactly like the Excel file: receipts, issues and balance, each with its quantity, unit cost and total. |
| **Correct a card** | Move rows by dragging or with the arrow keys, change a month, reference, quantity or unit cost, and take a row out or put it back. The costs below are computed again right away, and nothing is kept until **Save changes**. |
| **Go back anytime** | **Undo changes** drops what isn't saved yet. **Back to the e-PINS version** removes every correction on the card. |
| **Yearly summaries** | Office Supplies and Other Supplies and Materials, for the whole year or from one month to another. |
| **Items and beginning balances** | Put each item under the right summary, and enter its beginning balance once. Every later year is computed from it. |
| **Excel files** | The card and the summaries follow Finance's own template, with the seal, colors and number formats. |

## Screenshots

<p align="center">
  <img src="docs/screenshots/edit-ledger-card.png" width="88%" alt="A Supplies Ledger Card with one row moved and another row open for editing"><br>
  <sub><b>Correcting a card:</b> the July delivery was moved up and the March row is open. Nothing is kept until it's saved.</sub>
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/ledger-and-summaries.png" alt="The main page with the two yearly summaries"><br><sub><b>Ledger and summaries:</b> choose the year and the months.</sub></td>
    <td width="50%"><img src="docs/screenshots/item-summary.png" alt="The monthly summary sheet of one item"><br><sub><b>Summary sheet:</b> the same item, month by month.</sub></td>
  </tr>
</table>

<sub>Screenshots show sample data.</sub>

## Where the numbers come from

```mermaid
flowchart LR
    A["📦 e-PINS<br/>deliveries and issued RIS"] --> C["🧮 Moving average<br/>top to bottom"]
    B["✍️ Beginning balance<br/>entered by Finance"] --> C
    E["📝 Changes Finance<br/>saved on the card"] --> C
    C --> D["Supplies Ledger Card"]
    C --> F["Yearly summaries"]
    C --> G["Next year's<br/>beginning balance"]
```

* A delivery changes the average unit cost. An issue uses the average at that point, the same cost as the RSMI printed in e-PINS.
* The changes are kept in their own table, and only the differences are saved. **e-PINS is never changed**: its stock, prices and RSMI stay as they are. So the issue cost on a corrected card can differ from the RSMI.
* New deliveries and issues recorded in e-PINS later still appear on a card that was corrected.
* If two people change the same card, the second one is told, so no work is lost without a warning.

## Tech stack

| Layer | Used |
|---|---|
| Web app | ASP.NET Core **.NET 10**, Blazor Web App (**Interactive Server**) |
| Data | **MySQL 8.0.16+**, Entity Framework Core 9 with Pomelo, one short-lived `DbContext` per operation |
| Excel | **ClosedXML**: ledger cards and summaries |
| Sign-in | Cookie authentication, **bcrypt**, antiforgery, per-IP rate limit, lockout, sessions re-checked every 5 min |
| UI | Bootstrap 5.3 and Bootstrap Icons, served locally (works without internet) |
| Hosting | IIS (MonsterASP.NET), HTTPS, sign-in keys stored in MySQL |

## Project structure

```text
AMS_Finance_Ledger_&_Summary/
├─ Components/
│  ├─ Layout/        MainLayout (top bar), EmptyLayout, ReconnectModal
│  ├─ Pages/         Home (ledger cards and summaries), Items (groups and beginning balances), Login, Password
│  └─ Shared/        LedgerCardPreview (the card and its editing), ItemPicker, Dropdown, StatusModal
├─ Data/             FinanceDb
├─ Services/
│  ├─ LedgerData.cs            All reads and writes of the ledger
│  ├─ MovingAverageLedger.cs   The cost calculation (same file as in e-PINS)
│  ├─ LedgerEdits.cs           The changes Finance saves on a card
│  ├─ LedgerExcel.cs           The Excel files
│  └─ Security.cs              Sign-in and sessions
└─ wwwroot/          css/finance.css, js/, lib/ (Bootstrap, icons), images/
```

## Getting started

### 1. Requirements
* [.NET 10 SDK](https://dotnet.microsoft.com/download)
* MySQL **8.0.16 or newer**
* The **database scripts** from the [e-SRS repository](https://github.com/Oshinobi-obi/AMS_Shopee/tree/master/AMS_Shopee/Database). The three websites share one database.

### 2. Database
Run the scripts in order, as described in the [e-SRS README](https://github.com/Oshinobi-obi/AMS_Shopee#2-database). This site needs `022_finance_ledger.sql`, `023_signed_out_sessions.sql` and `024_finance_ledger_edits.sql`. Without `024` the cards still open, but can't be edited.

### 3. Connection string (never in Git)
Keep the quotes: the folder name contains `&`.
```bash
cd "AMS_Finance_Ledger_&_Summary"
dotnet user-secrets set "ConnectionStrings:Default" "server=localhost;port=3306;database=ams_stockwatch;user=YOUR_USER;password=YOUR_PASSWORD;"
```

### 4. Run
```bash
dotnet run
```
The site opens at the sign-in page, on http://localhost:5200. Finance accounts are created by the AMS Super Admin in **e-PINS → Accounts**. Then set up **Items & Beginning Balances** first, and the cards follow.

## Configuration

| Setting | Where | Purpose |
|---|---|---|
| `ConnectionStrings:Default` | User Secrets (dev) / `ConnectionStrings__Default` environment variable (server) | MySQL connection. Never in a file |
| `https_port` | `appsettings.Production.json` | Redirects `http://` to HTTPS (usually `443`) |
| `DataProtection:UseDpapi` | `appsettings.Production.json` | Set to `false` on shared hosts that don't allow Windows DPAPI |
| `Auth:AllowHttpCookies` | `appsettings.Production.json` | **Temporary** switch for a server without SSL. Keep it off |

`appsettings.Production.json`, `App_Data/` and publish profiles are excluded by `.gitignore`.

## Deployment (MonsterASP.NET)
1. Run the new database scripts on the hosted database **before** publishing.
2. In the control panel, add the environment variable `ConnectionStrings__Default` with the hosted connection string.
3. Create `appsettings.Production.json` with `"https_port": 443` and `"DataProtection": { "UseDpapi": false }`.
4. Publish with this site's own Web Deploy profile, turn on **SSL / Force HTTPS**, then restart the site.

## Security at a glance
* Only Finance accounts and the Super Admin can sign in.
* Parameterized SQL everywhere, so typed text can't change a query.
* bcrypt password hashes with at least 12 characters; 5 wrong tries lock an account for 15 minutes; at most 40 sign-in attempts per IP every 5 minutes.
* Sessions are re-checked every 5 minutes, and signing out really ends the session. "Keep me signed in" lasts at most 7 days.
* Every saved change to a card, a group or a beginning balance is written in the activity log of e-PINS.
* HTTPS-only cookies and a strict Content Security Policy.

## Related
* **[e-PINS](https://github.com/Oshinobi-obi/AMS_Storage_and_Report_System)**, the AMS admin site: approvals, inventory, property records, RSMI.
* **[e-SRS](https://github.com/Oshinobi-obi/AMS_Shopee)**, the office portal: catalog, cart and RIS. It also holds the database scripts.

---

<p align="center">
  <sub>Built for the <b>Finance Division, DepEd NCR</b> by <a href="https://github.com/Oshinobi-obi">Oshinobi</a>. For internal use of the Regional Office.</sub>
</p>
