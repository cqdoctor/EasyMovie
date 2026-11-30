# 🎬 EasyMovie — Manage Your Movie Collection with Ease

A Windows desktop movie collection manager built with WPF + Material Design + SQLite, with a VLC playback core, multi-source metadata matching, and a fully bilingual UI.

English | [简体中文](README.zh-CN.md)

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)
![WPF](https://img.shields.io/badge/WPF-Material_Design_5.2-68217A)
![SQLite](https://img.shields.io/badge/SQLite-EF_Core_9-003B57?logo=sqlite)
![Player](https://img.shields.io/badge/Player-LibVLCSharp_3.9.3-orange)
![Tests](https://img.shields.io/badge/Tests-752-brightgreen)
![License](https://img.shields.io/badge/License-MIT-green)

## 📥 Download

> Don't want to compile? Grab the portable build, unzip and run.

| Platform | Download |
|----------|----------|
| Windows x64 | [![GitHub Release](https://img.shields.io/github/v/release/cqdoctor/EasyMovie?label=Latest)](https://github.com/cqdoctor/EasyMovie/releases/latest) |

Download `EasyMovie-win-x64.zip` from [Releases](https://github.com/cqdoctor/EasyMovie/releases), unzip, and run `EasyMovie.Client.exe`. No installer — the playback core (`libvlc`) is bundled in the package.

## 📸 Screenshot

<p align="center">
  <img src="screenshot.png" alt="EasyMovie main window" width="85%" />
</p>

## ✨ Features

### 🏠 Dashboard
- Startup homepage: recently added / recently watched / favorites / most-watched directors
- Click any card to jump straight to the movie detail or start playback

### 🎬 Movie Library
- **Four view modes** — table / card / poster wall / collections
- **Quick filters** — one-click All / Favorites / Watchlist tabs
- **Search & filter** — full-text search plus advanced filter (category / year / rating / status / favorite / tags with AND-OR)
- **Pinyin search** — Chinese full spelling or initials
- **Reusable filter presets** — save and reload filter combinations; legacy presets are normalized on load
- **Batch edit** — multi-select and change category / status / rating / favorite at once
- **Sort & paginate** — multi-field sorting, first/last page and jump-to-page
- **Missing-file alert** — play button disabled with a tooltip when the local file is gone
- **Instant first page** — the first page renders immediately, filter data initializes in the background

### 🎥 Player
- **Embedded playback** — LibVLCSharp player inside the main window, with the control overlay drawn on top
- **Hardware decoding** — `d3d11va` by default (avoids the `dxva2` white-block issue), with a switchable software fallback
- **Tracks** — subtitle and audio track switching read from media track info, not from playback state
- **A–B repeat** — set point A / B and loop that segment
- **A/V sync** — audio and subtitle delay adjustment
- **Picture adjustment** — brightness / contrast / saturation / hue / gamma
- **Playback speed & frame stepping** — presets plus single-frame advance
- **Snapshot, fullscreen, mini mode** — and exiting fullscreen restores the main window chrome

### 📁 Categories & Tags
- Multi-level category tree with unlimited nesting
- Custom colour tags with many-to-many association
- Categories and tags managed on one page
- Auto-categorize by country when metadata is fetched

### 🎞️ Movie Collections
- Create / edit / delete collections ("Marvel Universe", "Harry Potter", …)
- Poster wall per collection with play and detail buttons
- Add / remove members, search with pinyin support, explicit ordering

### ⭐ Ratings & Records
- 1–10 rating, watch status (not watched / want to watch / watched), notes, favorites
- Click the status text in the list to cycle through statuses
- Playing a movie marks it watched and creates a watch log
- Duplicate detection with one-click cleanup

### 📅 Watch Calendar
- Month-by-month watch log browsing, today highlighted
- Watch logs created automatically when playing or marking watched
- Cells show movie titles; hover for the rating

### 📊 Statistics
- Overview cards: total / watched / want-to-watch / not-watched / ratings / favorites / total runtime
- Rating distribution, yearly trend, monthly watch count, director and cast ranking, country and runtime distribution
- **External rating backfill** — when a personal rating is missing, the locally cached external rating (Douban / TMDB) is used. Fully local, zero network.

### 🔗 Movie Relations
- Director–actor collaboration graph
- Click a person node to highlight their edges and list the shared movies
- Shortest collaboration path between any two people

### 📰 Movie News
- Trending titles from public sources, cached locally
- One-click fetch of details for a news item and add it to the library

### 🤖 AI Recommendations
- Multi-turn chat grounded in your own library profile (genres, directors, tags, ratings)
- Presets for OpenAI / DeepSeek / Zhipu GLM / Qwen / Baidu ERNIE / Moonshot / Doubao / Ollama, plus any OpenAI-compatible endpoint
- API key, endpoint and model configured in Settings, with a one-click connection test
- Streaming replies, token by token

### 🔥 Watch Heatmap
- GitHub-style 53 × 7 matrix, adapting to the light/dark theme
- Hover a cell for the date and that day's movies
- Streak / total / busiest-day cards and a top-10 most active days list

### 📦 Data Management
- CSV / JSON import and export, full database backup and restore
- Folder import: scan local video files and match metadata
- Scheduled automatic backups with a browsable history (restore or delete)
- Manual backup and "open backup folder" shortcut

### 🌐 Multi-Source Metadata
- **Chained sources** — Douban / TMDB / OMDb / 1905 / Maoyan / Baidu Baike, tried in order with per-source guards (half-open circuit breaker, cooldown, proxy retry)
- **Offline cache first** — a `cache.db` hit wins over the network, which is what keeps the app usable under rate limits
- **Poster download** with a disk cache under `%LocalAppData%/EasyMovie/Posters`
- **Single cleanup choke point** — JS template variables, invalid name labels and HTML are stripped in one place before anything is written
- **Title matching** — candidate ranking with year tolerance, metadata-overlap evidence and rejection reasons logged for review

### ⌨️ Keyboard Shortcuts
- Every player and library action is bindable; click-to-record with conflict detection
- Persisted locally and restored on start
- Defaults cover search / add / delete / refresh / cycle view and the full player control set

### 🎨 UI & Experience
- Light / dark / follow-system theme with live switching; five colour skins defined in one catalog (`Themes/SkinCatalog.cs`) — adding a skin needs no view changes
- UI chrome (section markers, bars, legends, card gradients) references the theme's primary/secondary brushes rather than fixed hex, so a skin switch repaints the whole app; chart series and tag palettes stay hardcoded on purpose, and `acceptance/theme-audit.js` fails if brand colours creep back into chrome
- The title-bar colours are derived from the active skin **and** the current light/dark mode, with automatic black/white text contrast
- Custom `#RRGGBB` primary accent (live preview, apply/reset); a poster-accent toggle temporarily repaints the UI from the movie being viewed and restores it afterwards
- Export / import the whole look as a shareable theme JSON — appearance only (skin, mode, accent, poster toggle); API keys, cookies and proxy settings are never included, and invalid files are rejected wholesale
- **Bilingual UI (zh-CN / en-US)** — switching applies live, no restart
- Collapsible navigation groups, Material Design dialogs instead of system message boxes
- Failures are summarized in a localized message that points at `logs/crash.log` for the details

## 🌏 Localization

The UI is fully localized — no hardcoded strings in XAML or code-behind.

| Piece | Where |
|---|---|
| Dictionaries | `EasyMovie.Client/Strings/Strings.zh-CN.xaml` / `Strings.en-US.xaml` (752 keys each, identical key sets) |
| Lookup | `{DynamicResource Key}` in XAML, `LanguageManager.GetString("Key")` in code |
| Formatted text | Keys containing `{0}` are code-only and must be used through `string.Format` — referencing them from XAML throws `FormatException` |

Three guards keep it that way, because a missing key is silent by design (`DynamicResource` just renders nothing):

1. `LanguageManager.GetString` degrades to the key name instead of throwing, so one bad entry cannot take the app down.
2. `ValidateDictionary` instantiates every entry at startup and names any bad key in `logs/startup.log`.
3. `MovieListHeadlessTest` instantiates both dictionaries entry by entry, then swaps the UI to `en-US` and walks the real control trees, failing on any Chinese left behind. `acceptance/i18n-audit.js` does the static half: it counts hardcoded Chinese and verifies every referenced key exists in both dictionaries (`exitCode=1` on any gap). `acceptance/theme-audit.js` covers the visual side: it flags brand colours hardcoded into UI chrome while exempting chart series and tag palettes.

Adding a language means two things: copy a dictionary, and add the language to the switch in Settings.

## 🛠️ Tech Stack

| Layer | Technology |
|---|---|
| UI | WPF + MaterialDesignInXamlToolkit 5.2 |
| MVVM | CommunityToolkit.Mvvm 8.4 |
| Playback | LibVLCSharp.WPF 3.9.3 (VLC core) |
| Database | SQLite + EF Core 9 (code-first, hand-written idempotent migrations) |
| CSV | CsvHelper 33 |
| Logging | Serilog 4.2 |
| Testing | xUnit + Moq + FluentAssertions (752 cases) |

## 📁 Project Structure

```
EasyMovie/
├── EasyMovie.Client/       # WPF desktop client
│   ├── Views/              # Library / Detail / Player / Categories / Stats / Calendar / Relations / News / AI / Heatmap / Settings
│   ├── ViewModels/         # View models (CommunityToolkit.Mvvm)
│   ├── Strings/            # i18n dictionaries (zh-CN / en-US)
│   ├── Converters/         # Value converters
│   └── Helpers/            # UiDefer, poster cache, and other UI-thread helpers
├── EasyMovie.Core/         # Pure business layer, no WPF dependency, unit-testable
│   ├── Models/             # Movie, Category, Tag, SavedFilter, MovieFilterState ...
│   ├── Helpers/            # MovieQueryBuilder / TextCleaner / MovieTitleMatcher / SavedFilterMapper
│   ├── Interfaces/         # Service contracts
│   └── Services/           # Business logic
├── EasyMovie.Data/         # Data access
│   ├── Repositories/       # Repository implementations (narrow projections, stub-entity writes)
│   ├── StatisticsService / CollectionService / WatchLogService
│   ├── RatingBackfill / MovieBootstrapService / AiLibrarySummaryService
│   └── DbHelper            # Idempotent schema + index bootstrap
├── EasyMovie.Tools/        # Integrations
│   ├── ImportExport/       # CSV / JSON import and export
│   ├── MovieApi/           # Douban / TMDB / OMDb / 1905 / Maoyan / Baidu Baike clients + local cache
│   └── AIChat/             # LLM client (OpenAI-compatible, streaming)
├── EasyMovie.Tests/        # Core + data tests (694)
├── EasyMovie.Client.Tests/ # Client-side tests, STA + UseWPF (58)
├── EasyMovie.BackfillRunner/ # Standalone rating/metadata backfill CLI
├── MovieListHeadlessTest/  # Headless host: instantiates real views, drives load/page/switch, guards i18n
└── acceptance/             # Audit tooling (i18n scan, snapshot/diff scripts)
```

## 🚀 Build & Run

```bash
# Restore
dotnet restore EasyMovie.sln

# Build
dotnet build EasyMovie.sln -c Debug

# Run
dotnet run --project EasyMovie.Client/EasyMovie.Client.csproj

# Tests
dotnet test EasyMovie.Tests/EasyMovie.Tests.csproj
dotnet test EasyMovie.Client.Tests/EasyMovie.Client.Tests.csproj

# Headless UI regression + i18n guard
MovieListHeadlessTest/bin/Debug/net10.0-windows/MovieListHeadlessTest.exe

# Portable build (requires the .NET 10 Desktop Runtime on the target machine)
dotnet publish EasyMovie.Client/EasyMovie.Client.csproj -c Release -r win-x64 --no-self-contained

# Self-contained portable build (bundles the runtime, nothing to install)
dotnet publish EasyMovie.Client/EasyMovie.Client.csproj -c Release -r win-x64 --self-contained
```

### Requirements

- .NET 10 SDK
- Windows 10 / 11 (x64)

### Diagnostic switches

| Switch | What it does |
|---|---|
| `--navbench` | Logs per-page navigation cost to `logs/startup.log` (`[导航]` lines) |
| `--probe-lang` | Resolves the language dictionaries and exits — used to diagnose resource loading without building a window |
| `--selftest <n>` | Drives the player through a scripted sequence for screenshot verification |
| `--ui-shot[=dir]` | Renders the real main window page by page (Dashboard / Statistics / Relation / Heatmap) under both light and dark themes to `ui-shot-*.png`, then exits — the only way to capture the title-bar skin and page-level colour work (never touches `settings.json`) |

## 📋 Development Progress

| Phase | Content | Status |
|---|---|---|
| 1 | Project skeleton + data layer | ✅ |
| 2 | Movie library UI, search and filter | ✅ |
| 3 | Categories / tags, rating and favorites | ✅ |
| 4 | Statistics panel with multiple charts | ✅ |
| 5 | Import / export, backup and restore | ✅ |
| 6 | Multi-source metadata integration | ✅ |
| 7 | Theme / settings / logging / packaging | ✅ |
| 8 | Renamed to EasyMovie | ✅ |
| 9 | i18n (Chinese / English) | ✅ |
| 10 | Advanced filter + saved presets | ✅ |
| 11 | Batch edit + duplicate detection | ✅ |
| 12 | Configurable keyboard shortcuts | ✅ |
| 13 | Movie collection management | ✅ |
| 14 | Watch calendar, quick filters, simplified watch status | ✅ |
| 15 | Dashboard, movie news, relation graph | ✅ |
| 16 | Pagination enhancement + instant first page | ✅ |
| 17 | Watch heatmap + AI recommendations (multi-provider) | ✅ |
| 18 | External rating backfill in statistics (local, zero network) | ✅ |
| 19 | Library logic moved to Core + headless regression host | ✅ |
| 20 | Unified player (removed the redundant fallback window) | ✅ |
| 21 | Startup performance: deferred visibility queries, narrow projections, poster cache warm-up | ✅ |
| 22 | Localization completed: 0 hardcoded strings, runtime and static guards | ✅ |
| 23 | Data safety: stub-entity write guards, single-column update tests | ✅ |

## 📄 License

MIT License

> 💡 If you find this project useful, please give it a Star ⭐!
