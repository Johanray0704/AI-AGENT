# RAP Technologies — AI Lead Research Agent

Global B2B Lead Research and Business Intelligence Agent built exclusively for **RAP Technologies** (Pondicherry, India) to discover, investigate, verify, score, and export potential **Structural Detailing** clients across any country (United States, India, Sweden, UK, Germany, UAE, etc.).

## Run Locally (Windows)

1. Double-click `Start-Agent.bat` (or run `dotnet run` inside `E:\AI AGENT`).
2. Open **http://localhost:5180** in your browser.
3. Click **Settings & API Key**, paste your **Gemini API key**, pick a model (e.g., `gemini-3.5-flash-lite`), choose **Web Search Mode** (`Auto` or `Free-Tier Web Search`), click **Test Connection**, and click **Save Settings**.

---

## Push to GitHub

`.gitignore` automatically excludes `.env`, `data/`, `exports/`, `bin/`, and `obj/` so your API key and lead database are never committed to GitHub.

```powershell
cd "E:\AI AGENT"
git init
git add .
git commit -m "Initial commit: RAP Technologies AI Lead Research Agent"
git branch -M main
git remote add origin https://github.com/YOUR_USERNAME/rap-lead-agent.git
git push -u origin main
```

GitHub Actions (`.github/workflows/ci.yml`) will automatically build and run `--self-test` on every push.

---

## Deploy to the Cloud from GitHub

Note: **GitHub Pages** only hosts static HTML/JS and cannot run `.NET 8.0`. Deploy the connected GitHub repository using any Docker/.NET cloud host below:

### Option A: Render.com (Included `render.yaml` Blueprint)
1. Push this repo to GitHub (recommended: **Private** repository).
2. In Render Dashboard → **New** → **Blueprint**, select your GitHub repository (`render.yaml` is detected automatically).
3. Render prompts you for `GEMINI_API_KEY` and auto-generates `RAP_ADMIN_PASSWORD` + mounts a persistent disk at `/data` (`RAP_DATA_DIR=/data`) so leads survive restarts.
4. Open your deployed Render URL and unlock the dashboard using the generated `RAP_ADMIN_PASSWORD` (found in Render → Service → Environment).

### Option B: Railway / Fly.io / Azure / Docker VPS
1. Connect your GitHub repository (or build from `Dockerfile`).
2. Set environment variables:
   - `GEMINI_API_KEY` = your Gemini API key
   - `GEMINI_MODEL` = `gemini-3.5-flash-lite` (or another enabled model)
   - `RAP_SEARCH_MODE` = `Auto` (or `FreeTierWebSearch`)
   - `RAP_ADMIN_PASSWORD` = a strong password to protect your hosted dashboard
   - `RAP_SESSION_SECRET` = a long random string (keeps login sessions valid across restarts)
   - `RAP_DATA_DIR` = `/data` (mount a persistent volume at `/data`!)
3. Expose port `8080` (cloud platforms set `PORT` automatically, and the app binds `0.0.0.0:$PORT`).

---

## Implemented Operating Modes (Commands 1–7)

- **Command 1 (`DISCOVER LEADS`)**: Multi-country discovery across all 4 ICP priority tiers with live progress polling and duplicate checks.
- **Command 2 (`DEEP RESEARCH`)**: Detailed investigation of a specific company, separating verified facts from opportunity assessments.
- **Command 3 (`QUALIFY LEADS`)**: Evidence-backed 100-point scoring (`25 + 20 + 20 + 15 + 10 + 10`) with quality-control guardrails (`LOW` confidence leads are never classified as High-priority).
- **Command 4 (`FIND DECISION MAKERS`)**: Public leadership & public business contact research (never fabricates names, emails, or phone numbers; marks missing fields `"Not Found"`).
- **Command 5 (`FIND OUTSOURCING OPPORTUNITIES`)**: Searches for capacity & demand signals (detailer hiring, steel fabrication expansions, major commercial/industrial project awards).
- **Command 6 (`EXPORT LEADS`)**: Spreadsheet-ready UTF-8 CSV and Markdown export with all 22 required Lead Database fields.
- **Command 7 (`WEEKLY MARKET REPORT`)**: Executive Markdown summary saved to `exports/`.

## CLI Commands

```powershell
dotnet run -- --self-test
dotnet run -- discover "India" "Tamil Nadu,Maharashtra" 5
dotnet run -- deep-research "Company Name" "https://company.com"
dotnet run -- qualify
dotnet run -- decision-makers RAP-0001
dotnet run -- outsourcing "United States" 5
dotnet run -- export
dotnet run -- weekly-report
dotnet run -- list
```
