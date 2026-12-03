using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RapLeadAgent.Models;
using RapLeadAgent.Services;

var baseDir = AppContext.BaseDirectory;
// When running via `dotnet run`, prefer the project directory so data/ and exports/ live in E:\AI AGENT
var currentDir = Directory.GetCurrentDirectory();
if (File.Exists(Path.Combine(currentDir, "RapLeadAgent.csproj")))
{
    baseDir = currentDir;
}
else if (Directory.Exists(@"E:\AI AGENT") && File.Exists(@"E:\AI AGENT\RapLeadAgent.csproj"))
{
    baseDir = @"E:\AI AGENT";
}

if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
{
    var exitCode = RunSelfTests();
    return exitCode;
}

var dataRootDir = Environment.GetEnvironmentVariable("RAP_DATA_DIR");
var configService = new ConfigService(baseDir, dataRootDir);
var geminiClient = new GeminiClient();
var webResearchService = new WebResearchService();
var leadDb = new LeadDatabaseService(baseDir, dataRootDir);
var agent = new LeadResearchAgent(configService, geminiClient, webResearchService, leadDb);

// Support direct CLI command execution if arguments are passed (other than --urls / --port)
if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
{
    return await RunCliCommandAsync(args, agent, leadDb, configService);
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = baseDir
});
builder.Services.ConfigureHttpJsonOptions(opts =>
{
    opts.SerializerOptions.PropertyNameCaseInsensitive = true;
    opts.SerializerOptions.WriteIndented = true;
});

var port = Environment.GetEnvironmentVariable("PORT")
    ?? Environment.GetEnvironmentVariable("RAP_AGENT_PORT")
    ?? "5180";
var bindAll = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PORT")) ||
              string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Environment.GetEnvironmentVariable("RAP_BIND_ALL"), "true", StringComparison.OrdinalIgnoreCase);
var bindHost = bindAll ? "0.0.0.0" : "localhost";
builder.WebHost.UseUrls($"http://{bindHost}:{port}");

var adminPassword = Environment.GetEnvironmentVariable("RAP_ADMIN_PASSWORD")?.Trim() ?? string.Empty;
var sessionSecretRaw = Environment.GetEnvironmentVariable("RAP_SESSION_SECRET");
var sessionKey = !string.IsNullOrWhiteSpace(sessionSecretRaw)
    ? SHA256.HashData(Encoding.UTF8.GetBytes(sessionSecretRaw.Trim()))
    : RandomNumberGenerator.GetBytes(32);
const string SessionCookieName = "rap_session";

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// Protect all /api/* endpoints when RAP_ADMIN_PASSWORD is configured (cloud deployment mode)
app.Use(async (ctx, next) =>
{
    if (!string.IsNullOrEmpty(adminPassword) &&
        ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        !ctx.Request.Path.Equals("/api/health", StringComparison.OrdinalIgnoreCase) &&
        !ctx.Request.Path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase))
    {
        var token = ctx.Request.Cookies[SessionCookieName];
        if (!AuthHelpers.VerifySessionToken(token, sessionKey))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "Authentication required." });
            return;
        }
    }

    await next();
});

// Auth endpoints
app.MapGet("/api/auth/status", (HttpContext ctx) =>
{
    var authRequired = !string.IsNullOrEmpty(adminPassword);
    var authenticated = !authRequired || AuthHelpers.VerifySessionToken(ctx.Request.Cookies[SessionCookieName], sessionKey);
    return Results.Ok(new { authRequired, authenticated });
});

app.MapPost("/api/auth/login", (HttpContext ctx, LoginRequest req) =>
{
    if (string.IsNullOrEmpty(adminPassword))
    {
        return Results.Ok(new { ok = true, authRequired = false, authenticated = true });
    }

    var candidateBytes = SHA256.HashData(Encoding.UTF8.GetBytes((req.Password ?? string.Empty).Trim()));
    var expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(adminPassword));
    if (!CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
    {
        return Results.Json(new { ok = false, error = "Invalid password." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var token = AuthHelpers.CreateSessionToken(sessionKey, DateTimeOffset.UtcNow.AddDays(7));
    var isHttps = ctx.Request.IsHttps ||
                  string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

    ctx.Response.Cookies.Append(SessionCookieName, token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = isHttps,
        Expires = DateTimeOffset.UtcNow.AddDays(7),
        Path = "/"
    });

    return Results.Ok(new { ok = true, authRequired = true, authenticated = true });
});

app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete(SessionCookieName, new CookieOptions { Path = "/" });
    return Results.Ok(new { ok = true });
});

// Health & Settings
app.MapGet("/api/health", () =>
{
    if (!string.IsNullOrEmpty(adminPassword))
    {
        return Results.Ok(new
        {
            status = "ok",
            agent = "RAP Technologies – AI Lead Research Agent",
            authRequired = true
        });
    }

    return Results.Ok(new
    {
        status = "ok",
        agent = "RAP Technologies – AI Lead Research Agent",
        workspace = baseDir,
        leadCount = leadDb.GetAll().Count,
        authRequired = false
    });
});

app.MapGet("/api/settings", () => Results.Ok(configService.GetPublicView()));

app.MapPost("/api/settings", (UpdateSettingsRequest req) =>
{
    var updated = configService.UpdateSettings(req.GeminiApiKey, req.GeminiModel, req.RapProfile, req.SearchMode);
    return Results.Ok(updated);
});

app.MapPost("/api/settings/test", async (TestKeyRequest? req, CancellationToken ct) =>
{
    var current = configService.GetSettings();
    var apiKey = !string.IsNullOrWhiteSpace(req?.GeminiApiKey) && !req.GeminiApiKey.Contains("****")
        ? req.GeminiApiKey.Trim()
        : current.GeminiApiKey;
    var model = !string.IsNullOrWhiteSpace(req?.GeminiModel)
        ? req.GeminiModel.Trim()
        : current.GeminiModel;

    var (ok, message) = await geminiClient.TestConnectionAsync(apiKey, model, ct);
    return ok
        ? Results.Ok(new { ok = true, message })
        : Results.BadRequest(new { ok = false, message });
});

app.MapPost("/api/settings/models", async (TestKeyRequest? req, CancellationToken ct) =>
{
    var current = configService.GetSettings();
    var apiKey = !string.IsNullOrWhiteSpace(req?.GeminiApiKey) && !req.GeminiApiKey.Contains("****")
        ? req.GeminiApiKey.Trim()
        : current.GeminiApiKey;

    if (string.IsNullOrWhiteSpace(apiKey))
    {
        return Results.BadRequest(new { error = "Enter your Gemini API key first to fetch live available models." });
    }

    try
    {
        var liveModels = await geminiClient.ListAvailableModelsAsync(apiKey, ct);
        return Results.Ok(new { models = liveModels });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

// Leads CRUD
app.MapGet("/api/leads", (string? search, string? country, string? state, string? category, string? priority, string? confidence) =>
{
    var leads = leadDb.GetAll().AsEnumerable();

    if (!string.IsNullOrWhiteSpace(search))
    {
        var q = search.Trim();
        leads = leads.Where(l =>
            l.CompanyName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.LeadId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.Headquarters.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.Country.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.State.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.StructuralServices.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            l.DecisionMakerName.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(country) && !country.Equals("All", StringComparison.OrdinalIgnoreCase))
    {
        leads = leads.Where(l => l.Country.Contains(country.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(state) && !state.Equals("All", StringComparison.OrdinalIgnoreCase))
    {
        leads = leads.Where(l => l.State.Equals(state.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase))
    {
        leads = leads.Where(l => l.CompanyCategory.Contains(category.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(priority) && !priority.Equals("All", StringComparison.OrdinalIgnoreCase))
    {
        leads = leads.Where(l => l.LeadPriority.Contains(priority.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(confidence) && !confidence.Equals("All", StringComparison.OrdinalIgnoreCase))
    {
        leads = leads.Where(l => l.ResearchConfidence.Equals(confidence.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    return Results.Ok(leads.ToList());
});

app.MapGet("/api/leads/{leadId}", (string leadId) =>
{
    var lead = leadDb.GetById(leadId);
    return lead is null ? Results.NotFound(new { error = $"Lead {leadId} not found." }) : Results.Ok(lead);
});

app.MapDelete("/api/leads/{leadId}", (string leadId) =>
{
    return leadDb.DeleteLead(leadId)
        ? Results.Ok(new { deleted = true, leadId })
        : Results.NotFound(new { error = $"Lead {leadId} not found." });
});

// 7 Operating Modes
app.MapPost("/api/commands/discover", async (DiscoverLeadsRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.DiscoverLeadsAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

app.MapPost("/api/commands/deep-research", async (DeepResearchRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.DeepResearchAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

app.MapPost("/api/commands/qualify", async (QualifyLeadsRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.QualifyLeadsAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

app.MapPost("/api/commands/decision-makers", async (FindDecisionMakersRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.FindDecisionMakersAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

app.MapPost("/api/commands/outsourcing", async (FindOutsourcingOpportunitiesRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.FindOutsourcingOpportunitiesAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

app.MapGet("/api/commands/export", (string? minPriority, string? country, string? state, string? format) =>
{
    var res = agent.ExportLeads(minPriority, state, saveFile: true, country: country);
    if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
    {
        var csv = leadDb.ExportCsv(res.Leads);
        var bytes = new UTF8Encoding(true).GetBytes(csv);
        return Results.File(bytes, "text/csv; charset=utf-8", $"rap-leads-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    return Results.Ok(res);
});

app.MapPost("/api/commands/weekly-report", async (WeeklyReportRequest req, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await agent.GenerateWeeklyMarketReportAsync(req, ct));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { success = false, error = ex.Message });
    }
});

// Async Background Jobs (prevents browser HTTP timeouts on 10–20 lead batches and streams live progress)
var jobs = new ConcurrentDictionary<string, ResearchJob>(StringComparer.OrdinalIgnoreCase);

IResult StartJob(string commandName, Func<ResearchJob, CancellationToken, Task<CommandExecutionResult>> work)
{
    var job = new ResearchJob
    {
        JobId = Guid.NewGuid().ToString("N")[..12],
        Command = commandName,
        Status = "running",
        StartedAtUtc = DateTime.UtcNow
    };
    jobs[job.JobId] = job;

    _ = Task.Run(async () =>
    {
        try
        {
            var res = await work(job, job.Cts.Token);
            lock (job.Sync)
            {
                job.Result = res;
                job.Status = job.Cts.IsCancellationRequested ? "cancelled" : "completed";
                job.CompletedAtUtc = DateTime.UtcNow;
            }
        }
        catch (OperationCanceledException)
        {
            lock (job.Sync)
            {
                job.Status = "cancelled";
                job.Error = "Cancelled by user. Any leads already verified were saved.";
                job.CompletedAtUtc = DateTime.UtcNow;
            }
        }
        catch (Exception ex)
        {
            lock (job.Sync)
            {
                job.Status = "failed";
                job.Error = ex.Message;
                job.CompletedAtUtc = DateTime.UtcNow;
            }
        }
    });

    return Results.Accepted($"/api/jobs/{job.JobId}", new { jobId = job.JobId, status = job.Status });
}

app.MapPost("/api/jobs/discover", (DiscoverLeadsRequest req) =>
    StartJob("COMMAND 1: DISCOVER LEADS", (job, ct) =>
        agent.DiscoverLeadsAsync(
            req,
            ct,
            onTrace: msg => job.AddTrace(msg),
            onLeadSaved: lead => job.AddSavedLead(lead))));

app.MapPost("/api/jobs/deep-research", (DeepResearchRequest req) =>
    StartJob("COMMAND 2: DEEP RESEARCH", (job, ct) => agent.DeepResearchAsync(req, ct)));

app.MapPost("/api/jobs/qualify", (QualifyLeadsRequest req) =>
    StartJob("COMMAND 3: QUALIFY LEADS", (job, ct) => agent.QualifyLeadsAsync(req, ct)));

app.MapPost("/api/jobs/decision-makers", (FindDecisionMakersRequest req) =>
    StartJob("COMMAND 4: FIND DECISION MAKERS", (job, ct) => agent.FindDecisionMakersAsync(req, ct)));

app.MapPost("/api/jobs/outsourcing", (FindOutsourcingOpportunitiesRequest req) =>
    StartJob("COMMAND 5: FIND OUTSOURCING OPPORTUNITIES", (job, ct) => agent.FindOutsourcingOpportunitiesAsync(req, ct)));

app.MapPost("/api/jobs/weekly-report", (WeeklyReportRequest req) =>
    StartJob("COMMAND 7: WEEKLY MARKET REPORT", (job, ct) => agent.GenerateWeeklyMarketReportAsync(req, ct)));

app.MapGet("/api/jobs/{jobId}", (string jobId) =>
{
    if (!jobs.TryGetValue(jobId, out var job))
    {
        return Results.NotFound(new { error = "Job not found." });
    }

    return Results.Ok(job.ToSnapshot());
});

app.MapPost("/api/jobs/{jobId}/cancel", (string jobId) =>
{
    if (!jobs.TryGetValue(jobId, out var job))
    {
        return Results.NotFound(new { error = "Job not found." });
    }

    job.Cts.Cancel();
    return Results.Ok(new { cancelled = true, jobId });
});

Console.WriteLine($"RAP Technologies AI Lead Research Agent running at http://localhost:{port}");
Console.WriteLine($"Workspace: {baseDir}");
app.Run();
return 0;

static async Task<int> RunCliCommandAsync(
    string[] args,
    LeadResearchAgent agent,
    LeadDatabaseService leadDb,
    ConfigService configService)
{
    var cmd = args[0].Trim().ToLowerInvariant();
    switch (cmd)
    {
        case "discover":
        {
            var country = args.Length > 1 ? args[1] : "United States";
            var states = args.Length > 2 ? args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new List<string>();
            var count = args.Length > 3 && int.TryParse(args[3], out var c) ? c : 5;
            var res = await agent.DiscoverLeadsAsync(new DiscoverLeadsRequest { Country = country, States = states, Count = count });
            Console.WriteLine(JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true }));
            return res.Success ? 0 : 1;
        }
        case "deep-research":
        {
            var company = args.Length > 1 ? args[1] : string.Empty;
            var website = args.Length > 2 ? args[2] : string.Empty;
            var res = await agent.DeepResearchAsync(new DeepResearchRequest { CompanyName = company, Website = website });
            Console.WriteLine(JsonSerializer.Serialize(res, new JsonSerializerOptions { WriteIndented = true }));
            return res.Success ? 0 : 1;
        }
        case "qualify":
        {
            var res = await agent.QualifyLeadsAsync(new QualifyLeadsRequest());
            Console.WriteLine(res.Summary);
            return 0;
        }
        case "decision-makers":
        {
            var target = args.Length > 1 ? args[1] : string.Empty;
            var req = target.StartsWith("RAP-", StringComparison.OrdinalIgnoreCase)
                ? new FindDecisionMakersRequest { LeadId = target }
                : new FindDecisionMakersRequest { CompanyName = target };
            var res = await agent.FindDecisionMakersAsync(req);
            Console.WriteLine(res.Summary);
            return 0;
        }
        case "outsourcing":
        {
            var country = args.Length > 1 ? args[1] : "United States";
            var count = args.Length > 2 && int.TryParse(args[2], out var c) ? c : 5;
            var res = await agent.FindOutsourcingOpportunitiesAsync(new FindOutsourcingOpportunitiesRequest { Country = country, Count = count });
            Console.WriteLine(res.Summary);
            return 0;
        }
        case "export":
        {
            var res = agent.ExportLeads(saveFile: true);
            Console.WriteLine($"{res.Summary}\nSaved to: {res.ReportPath}");
            return 0;
        }
        case "weekly-report":
        {
            var res = await agent.GenerateWeeklyMarketReportAsync(new WeeklyReportRequest { DaysBack = 7, SaveToFile = true });
            Console.WriteLine(res.ReportMarkdown);
            Console.WriteLine($"\nSaved to: {res.ReportPath}");
            return 0;
        }
        case "list":
        {
            foreach (var l in leadDb.GetAll())
            {
                Console.WriteLine($"{l.LeadId} | {l.CompanyName} | {l.State} | {l.LeadScore}/100 ({l.LeadPriority}) | {l.ResearchConfidence}");
            }
            return 0;
        }
        default:
            Console.WriteLine("Supported CLI commands: discover, deep-research, qualify, decision-makers, outsourcing, export, weekly-report, list, --self-test");
            return 1;
    }
}

static int RunSelfTests()
{
    var tempDir = Path.Combine(Path.GetTempPath(), $"rap_agent_test_{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        var db = new LeadDatabaseService(tempDir);

        // Test 1: Duplicate detection via normalized domain and company name
        var lead1 = new LeadRecord
        {
            CompanyName = "Apex Structural Steel, Inc.",
            OfficialWebsite = "https://www.apexstructuralsteel.com/about",
            Headquarters = "Houston, TX",
            State = "Texas",
            CompanyCategory = "Priority 2 - Steel Fabrication Companies",
            ResearchConfidence = "HIGH",
            SourceUrls = new List<string> { "https://www.apexstructuralsteel.com" },
            DecisionMakerName = "Jane Doe",
            ScoreBreakdown = new ScoreBreakdown
            {
                RelevanceToStructuralDetailing = 22,
                StructuralSteelProjectInvolvement = 18,
                PotentialOutsourcingOpportunity = 16,
                CompanySizeAndProjectActivity = 12,
                IdentifiableRelevantDecisionMaker = 8,
                RecentBusinessActivity = 8
            }
        };

        var (saved1, updated1) = db.UpsertLead(lead1);
        Assert(!updated1 && saved1.LeadId == "RAP-0001", "First lead should be RAP-0001");
        Assert(saved1.LeadScore == 84 && saved1.LeadPriority == "High-priority prospect", "Score 84 should be High-priority");

        var dupCheck = db.FindDuplicate("APEX STRUCTURAL STEEL LLC", "http://apexstructuralsteel.com", "Texas");
        Assert(dupCheck is not null && dupCheck.LeadId == "RAP-0001", "Duplicate detection should match normalized domain/name");

        // Test 2: Low confidence guardrail prevents High-priority classification
        var lowConfLead = new LeadRecord
        {
            CompanyName = "Unverified Steel Co.",
            OfficialWebsite = "https://unverifiedsteel.example.com",
            State = "Ohio",
            ResearchConfidence = "LOW",
            SourceUrls = new List<string> { "https://unverifiedsteel.example.com" },
            ScoreBreakdown = new ScoreBreakdown
            {
                RelevanceToStructuralDetailing = 25,
                StructuralSteelProjectInvolvement = 20,
                PotentialOutsourcingOpportunity = 20,
                CompanySizeAndProjectActivity = 15,
                IdentifiableRelevantDecisionMaker = 0,
                RecentBusinessActivity = 10
            }
        };
        var (saved2, _) = db.UpsertLead(lowConfLead);
        Assert(saved2.LeadScore == 59 && saved2.LeadPriority == "Moderate potential prospect",
            "Low confidence lead must NEVER be classified as High-priority or Good potential");

        // Test 3: CSV export has exact 22 columns and safe escaping
        var csv = db.ExportCsv(db.GetAll());
        var firstLine = csv.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)[0];
        var cols = firstLine.Split(',');
        Assert(cols.Length == 22, $"CSV should have 22 columns, got {cols.Length}");

        // Test 4: HTML text, email, and phone extraction
        const string sampleHtml = """
            <html><head><title>Midwest Steel Fabricators</title></head>
            <body>
              <script>var secret = 1;</script>
              <h1>Structural Steel Detailing &amp; Fabrication</h1>
              <p>Contact us at <a href="mailto:estimating@midweststeel.com">estimating@midweststeel.com</a> or (312) 555-0192.</p>
            </body></html>
            """;
        var plain = WebResearchService.ExtractPlainTextFromHtml(sampleHtml);
        Assert(plain.Contains("Structural Steel Detailing & Fabrication") && !plain.Contains("var secret"),
            "HTML extraction should decode entities and strip scripts");
        var emails = WebResearchService.ExtractPublicEmails(sampleHtml, plain);
        var phones = WebResearchService.ExtractUsPhoneNumbers(sampleHtml, plain);
        Assert(emails.Contains("estimating@midweststeel.com"), "Email extraction failed");
        Assert(phones.Contains("(312) 555-0192"), "Phone extraction failed");

        // Test 5: Gemini JSON fence stripping & flexible array-object unwrapping
        var unwrapped = GeminiClient.CleanJsonFence("Here is the JSON:\n```json\n{\"ok\": true}\n```");
        Assert(unwrapped == "{\"ok\": true}", "JSON fence cleanup failed");
        var flexObj = GeminiClient.DeserializeFlexibleJson<ScoreBreakdown>("[{\"relevanceToStructuralDetailing\": \"20\", \"structuralSteelProjectInvolvement\": 15}]");
        Assert(flexObj.RelevanceToStructuralDetailing == 20 && flexObj.StructuralSteelProjectInvolvement == 15,
            "Flexible JSON array/string-number deserialization failed");

        // Test 6: Bing RSS public search parser
        const string sampleRss = """
            <?xml version="1.0" encoding="utf-8"?>
            <rss version="2.0"><channel>
              <item>
                <title>Texas Steel Fabricators Inc.</title>
                <link>https://www.texassteelfab.com/</link>
                <description>AISC certified structural steel fabrication and detailing.</description>
              </item>
            </channel></rss>
            """;
        var rssItems = WebResearchService.ParseBingRssItems(sampleRss, "steel fabricators Texas");
        Assert(rssItems.Count == 1 && rssItems[0].Url == "https://www.texassteelfab.com/",
            "Bing RSS parser failed");
        const string sampleDdg = """
            <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fcvengineering.in%2F&amp;rut=123">CV Engineering Gujarat</a>
            <a class="result__snippet">Structural steel fabrication and erection in Gujarat, India.</a>
            """;
        var ddgItems = WebResearchService.ParseDuckDuckGoHtml(sampleDdg, "steel Gujarat");
        Assert(ddgItems.Count == 1 && ddgItems[0].Url == "https://cvengineering.in/" &&
               ddgItems[0].Title == "CV Engineering Gujarat",
            "DuckDuckGo HTML parser failed");

        // Test 7: Multi-country normalization & international phone extraction
        Assert(LeadResearchAgent.NormalizeCountryInput("Sweeden") == "Sweden" &&
               LeadResearchAgent.NormalizeCountryInput("america") == "United States" &&
               LeadResearchAgent.NormalizeCountryInput("India") == "India",
            "Country normalization failed");
        var intlPhones = WebResearchService.ExtractPublicPhoneNumbers(
            "<a href=\"tel:+46855512345\">Call</a>",
            "Chennai office: +91 44 2222 3333");
        Assert(intlPhones.Contains("+46855512345") && intlPhones.Contains("+91 44 2222 3333"),
            $"International phone extraction failed; got: [{string.Join(" | ", intlPhones)}]");

        // Test 8: Cloud session token signing & tamper rejection
        var testKey = RandomNumberGenerator.GetBytes(32);
        var validToken = AuthHelpers.CreateSessionToken(testKey, DateTimeOffset.UtcNow.AddHours(1));
        Assert(AuthHelpers.VerifySessionToken(validToken, testKey), "Valid session token should verify");
        Assert(!AuthHelpers.VerifySessionToken(validToken + "x", testKey), "Tampered session token must be rejected");
        var expiredToken = AuthHelpers.CreateSessionToken(testKey, DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert(!AuthHelpers.VerifySessionToken(expiredToken, testKey), "Expired session token must be rejected");

        Console.WriteLine("ALL SELF-TESTS PASSED (8/8)");
        return 0;
    }
    finally
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("ASSERTION FAILED: " + message);
        }
    }
}

public sealed record UpdateSettingsRequest(
    string? GeminiApiKey,
    string? GeminiModel,
    RapCompanyProfile? RapProfile,
    string? SearchMode = null);

public sealed record TestKeyRequest(
    string? GeminiApiKey,
    string? GeminiModel);

public sealed record LoginRequest(string? Password);

public static class AuthHelpers
{
    public static string CreateSessionToken(byte[] secretKey, DateTimeOffset expiresAt)
    {
        var exp = expiresAt.ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var payload = $"{exp}.{nonce}";
        using var hmac = new HMACSHA256(secretKey);
        var sig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
        return $"{payload}.{sig}";
    }

    public static bool VerifySessionToken(string? token, byte[] secretKey)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var parts = token.Split('.', 3);
        if (parts.Length != 3) return false;

        if (!long.TryParse(parts[0], out var expUnix)) return false;
        if (DateTimeOffset.FromUnixTimeSeconds(expUnix) < DateTimeOffset.UtcNow) return false;

        var payload = $"{parts[0]}.{parts[1]}";
        byte[] providedSig;
        try
        {
            providedSig = Convert.FromBase64String(parts[2]);
        }
        catch
        {
            return false;
        }

        using var hmac = new HMACSHA256(secretKey);
        var expectedSig = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return CryptographicOperations.FixedTimeEquals(providedSig, expectedSig);
    }
}

public sealed class ResearchJob
{
    public object Sync { get; } = new();
    public CancellationTokenSource Cts { get; } = new();
    public string JobId { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string Status { get; set; } = "running";
    public DateTime StartedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public string Error { get; set; } = string.Empty;
    public List<string> LiveTrace { get; } = new();
    public int SavedLeadCount { get; set; }
    public CommandExecutionResult? Result { get; set; }

    public void AddTrace(string msg)
    {
        lock (Sync)
        {
            LiveTrace.Add(msg);
        }
    }

    public void AddSavedLead(LeadRecord _)
    {
        lock (Sync)
        {
            SavedLeadCount++;
        }
    }

    public object ToSnapshot()
    {
        lock (Sync)
        {
            return new
            {
                jobId = JobId,
                command = Command,
                status = Status,
                elapsedSeconds = (int)((CompletedAtUtc ?? DateTime.UtcNow) - StartedAtUtc).TotalSeconds,
                savedLeadCount = SavedLeadCount,
                trace = Result?.Trace ?? LiveTrace.ToList(),
                error = Error,
                result = Result
            };
        }
    }
}
