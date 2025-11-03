# BillScraper

🪜 Phase 1: The Scraper (Minimum Viable Magic)

Goal: Get something working — even if it’s ugly.
You want to prove that you can fetch and extract key info from one site (say, your car insurance or electric bill).

## 🔧 Stack

C# (your comfort zone)

Playwright (preferred over Selenium now — faster, stabler, easier async handling)

Console or WinForms UI just to show output in a text box or table

## 🧩 Folder Layout
```
BillTracker/
│
├── Scrapers/
│   ├── IBillScraper.cs        # interface: Login(), FetchBillData()
│   ├── ElectricBillScraper.cs
│   ├── InternetBillScraper.cs
│   └── ...
│
├── Models/
│   └── BillRecord.cs          # Name, AmountDue, DueDate, Url, Success, Timestamp
│
├── Services/
│   └── ScraperManager.cs      # Runs all scrapers, returns combined list
│
└── Program.cs                 # Entry point (temporary UI)
```

## 🧠 Flow

Each scraper logs in → navigates to billing page → extracts AmountDue, DueDate, etc.

The ScraperManager runs each one and returns a list of BillRecord objects.

You display them in a DataGridView or console table.

Success and error logs print to the console (or a text box).

This gives you instant gratification and a foundation to build on — you’ll see it working before you ever touch databases or UIs.

💾 Phase 2: Add Local Database Storage

Goal: Keep and query results, rather than losing them each run.

🔧 Stack

SQLite via System.Data.SQLite or Dapper (simple ORM)

Add one table: Bills

Column	Type	Example
Id	int	1
Name	text	“Geico”
AmountDue	decimal	142.35
DueDate	date	2025-11-02
PaymentUrl	text	“https://geico.com/pay”

Success	bool	true
FetchedAt	datetime	2025-10-25T14:00
🧠 Flow

After each scraper run, upsert (update/insert) into SQLite.

Later, you’ll be able to query things like:

SELECT * FROM Bills WHERE DueDate <= date('now', '+7 days');


You can even add a “Mark Paid” field later.

💻 Phase 3: Build a Real Dashboard UI

Goal: A cozy, visual way to view all bills at once.

🔧 Stack options

WinForms (fast, easy)

WPF (prettier)

Blazor Desktop (if you want modern web UI but still local)

🧠 Components

DataGridView showing all bills

Color-coded rows:

Red = due soon

Green = paid

Gray = error fetching

Buttons:

“Refresh All” → re-runs scrapers

“Open Bill” → opens the URL in your browser

“Mark Paid” → updates database

Now you’ve got a self-contained system that feels like a real product.

☁️ Phase 4: Optional Cloud / Mobile

If you ever want phone access:

Sync SQLite to Supabase (Postgres).

Or just expose a lightweight API from your PC with ASP.NET and access it via browser or app.

This stage is pure bonus — everything already works offline.

❤️ ADHD-Friendly Tips for Success

One scraper = one victory. Treat each new bill website as its own “mini project.”

Never jump phases early. Don’t think about dashboards while debugging a scraper.

Commit after every milestone. Use Git (even privately). Version control = peace of mind.

Add a “status.txt” file in the project root where you jot what’s done, what’s next.
It’s grounding and prevents overwhelm after a break.