using System.Text;
using System.Text.Json.Serialization;
using RapLeadAgent.Models;

namespace RapLeadAgent.Services;

public sealed class LeadResearchAgent
{
    private static readonly Dictionary<string, string[]> DefaultRegionsByCountry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["United States"] = new[]
        {
            "Texas", "Ohio", "Pennsylvania", "Illinois", "Indiana",
            "North Carolina", "Georgia", "California", "Michigan", "Florida",
            "Virginia", "Tennessee", "Wisconsin", "Minnesota", "Arizona",
            "Washington", "Colorado", "New York", "Alabama", "Louisiana"
        },
        ["India"] = new[]
        {
            "Maharashtra", "Tamil Nadu", "Karnataka", "Gujarat", "Telangana",
            "Delhi NCR", "Andhra Pradesh", "West Bengal", "Rajasthan", "Punjab"
        },
        ["Sweden"] = new[]
        {
            "Stockholm", "Gothenburg", "Malmo", "Uppsala", "Vasteras", "Linkoping"
        },
        ["United Kingdom"] = new[]
        {
            "London", "Manchester", "Birmingham", "Leeds", "Sheffield", "Glasgow"
        },
        ["Germany"] = new[]
        {
            "North Rhine-Westphalia", "Bavaria", "Baden-Wurttemberg", "Hamburg", "Berlin"
        },
        ["Canada"] = new[]
        {
            "Ontario", "Alberta", "Quebec", "British Columbia"
        },
        ["Australia"] = new[]
        {
            "New South Wales", "Victoria", "Queensland", "Western Australia"
        },
        ["United Arab Emirates"] = new[]
        {
            "Dubai", "Abu Dhabi", "Sharjah"
        }
    };

    private readonly ConfigService _config;
    private readonly GeminiClient _gemini;
    private readonly WebResearchService _web;
    private readonly LeadDatabaseService _db;

    public LeadResearchAgent(
        ConfigService config,
        GeminiClient gemini,
        WebResearchService web,
        LeadDatabaseService db)
    {
        _config = config;
        _gemini = gemini;
        _web = web;
        _db = db;
    }

    // COMMAND 1: DISCOVER LEADS
    public async Task<CommandExecutionResult> DiscoverLeadsAsync(
        DiscoverLeadsRequest request,
        CancellationToken ct = default,
        Action<string>? onTrace = null,
        Action<LeadRecord>? onLeadSaved = null)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 1: DISCOVER LEADS" };
        void LogTrace(string msg)
        {
            result.Trace.Add(msg);
            onTrace?.Invoke(msg);
        }
        var settings = _config.GetSettings();
        var isAutoAll = request.Count <= 0;
        var targetCount = isAutoAll ? 30 : Math.Clamp(request.Count, 1, 30);
        var targetCountry = NormalizeCountryInput(request.Country);
        var isGlobal = IsGlobalCountry(targetCountry);
        var regions = request.States.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (regions.Count == 0)
        {
            regions = PickUnderrepresentedRegions(targetCountry, 3);
        }

        var icpFilter = string.IsNullOrWhiteSpace(request.IcpCategory) ? "All Priorities" : request.IcpCategory.Trim();
        var existingLeads = _db.GetAll();
        var existingSummary = string.Join(", ",
            existingLeads.Take(60).Select(l => $"{l.CompanyName} ({l.NormalizedDomain})"));

        var regionLabel = regions.Count > 0 ? string.Join(", ", regions) : targetCountry;
        LogTrace($"Target Country: {targetCountry} | Regions: {regionLabel} | ICP: {icpFilter} | Mode: {(isAutoAll ? "All available leads in region" : $"Up to {targetCount} leads")}");

        var systemPrompt = BuildRapSystemInstruction(settings.RapProfile, targetCountry);
        var discoveryPrompt = $$"""
            Execute COMMAND 1: DISCOVER LEADS for RAP Technologies.

            Target Country / Market: {{targetCountry}}
            Search across regions/states/cities: {{regionLabel}}
            ICP Focus: {{icpFilter}}
            Additional Focus / Keywords: {{(string.IsNullOrWhiteSpace(request.FocusQuery) ? "None specified" : request.FocusQuery)}}
            Target: Discover {{(isAutoAll ? "ALL distinct, verifiable matching companies available in the results" : $"up to {Math.Min(targetCount + 3, 30)} NEW distinct candidate companies")}}.

            Use multiple search angles:
            - Official structural engineering consultancies and steel structure design firms in {{targetCountry}}
            - Structural steel fabricators, steel construction contractors, and metal building manufacturers in {{targetCountry}}
            - Commercial/industrial general contractors executing steel-intensive projects in {{targetCountry}}
            - Structural detailing / CAD engineering outsourcing partners with capacity signals
            - Recent hiring for structural detailers, Tekla/SDS2 detailers, or major steel construction project announcements

            EXCLUDE these already-known companies (do not repeat them):
            {{(string.IsNullOrEmpty(existingSummary) ? "None yet" : existingSummary)}}

            For each candidate company you discover, provide:
            - Exact company name
            - Official website URL
            - Headquarters city, state/region, and country
            - Which ICP tier/category it fits
            - Concrete evidence from search results of structural steel / structural engineering / detailing relevance and any outsourcing or workload signals
            - Source URLs found

            Only include real, verifiable companies operating in {{(isGlobal ? "any country" : targetCountry)}}. Do NOT invent companies or URLs.
            """;

        var discoveryQueries = BuildDiscoveryQueries(targetCountry, regions, icpFilter, request.FocusQuery);
        var runState = new SearchRunState();

        var preSearchTraceIdx = result.Trace.Count;
        var searchResponse = await ExecuteWebSearchAsync(
            settings,
            systemPrompt,
            discoveryPrompt,
            discoveryQueries,
            targetCountry,
            temperature: 0.1,
            result.Trace,
            runState,
            ct,
            skipGeminiSynthesisOnFallback: true);
        for (int ti = preSearchTraceIdx; ti < result.Trace.Count; ti++)
        {
            onTrace?.Invoke(result.Trace[ti]);
        }

        var extractionPrompt = $$"""
            Extract ONLY genuine B2B prospect companies for RAP Technologies (Structural Detailing) in {{(isGlobal ? "any country" : targetCountry)}} from the search results below.

            STRICT FILTERING RULES:
            - ONLY include real companies in these 4 categories:
              1. Structural engineering consultancies / steel structure design firms
              2. Structural steel fabricators / PEB / metal building manufacturers / steel construction contractors
              3. Commercial/industrial building contractors executing steel-intensive projects
              4. Structural detailing / CAD engineering outsourcing companies
            - EXCLUDE and IGNORE YouTube, Wikipedia, social media pages, job boards, directories (Justdial, IndiaMART, TradeIndia, Yelp), news portals, book publishers, railway/ticketing portals (like IRCTC), or unrelated businesses.
            - EXCLUDE companies already listed in: {{(string.IsNullOrEmpty(existingSummary) ? "None" : existingSummary)}}
            - Only include companies explicitly supported by the search results below. Do NOT invent any company or URL.

            Search Results / Research Notes:
            {{searchResponse.Text}}

            Grounded Source URLs:
            {{string.Join("\n", searchResponse.Sources.Select(s => $"- {s.Title}: {s.Url}"))}}

            Return JSON matching:
            {
              "candidates": [
                {
                  "companyName": "string",
                  "officialWebsite": "string or Not Found",
                  "headquarters": "City, State/Region, Country or Not Found",
                  "state": "State or Region name",
                  "country": "Country name (e.g. {{(isGlobal ? "United States, India, Sweden, etc." : targetCountry)}})",
                  "icpCategory": "Priority 1 - Structural Engineering Firms | Priority 2 - Steel Fabrication Companies | Priority 3 - General Contractors | Priority 4 - Potential Outsourcing Partners",
                  "initialEvidence": "string",
                  "sourceUrls": ["url1", "url2"]
                }
              ]
            }
            """;

        var parsed = await _gemini.ExtractStructuredJsonAsync<CandidateListDto>(
            settings.GeminiApiKey,
            settings.GeminiModel,
            systemPrompt,
            extractionPrompt,
            temperature: 0.0,
            ct: ct);

        var addedCount = 0;
        var hitQuotaMidRun = false;
        foreach (var candidate in parsed.Candidates)
        {
            if (ct.IsCancellationRequested || addedCount >= targetCount) break;
            if (string.IsNullOrWhiteSpace(candidate.CompanyName) ||
                candidate.CompanyName.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dup = _db.FindDuplicate(candidate.CompanyName, candidate.OfficialWebsite, candidate.State, candidate.Headquarters);
            if (dup is not null)
            {
                result.SkippedDuplicates.Add($"{candidate.CompanyName} (matched existing {dup.LeadId}: {dup.CompanyName})");
                LogTrace($"Skipped duplicate: {candidate.CompanyName} -> {dup.LeadId}");
                continue;
            }

            LogTrace($"Investigating candidate: {candidate.CompanyName} ({candidate.OfficialWebsite})");

            try
            {
                var traceStart = result.Trace.Count;
                var investigated = await InvestigateAndScoreCompanyAsync(
                    settings,
                    candidate.CompanyName,
                    candidate.OfficialWebsite,
                    string.IsNullOrWhiteSpace(candidate.Country) ? targetCountry : candidate.Country,
                    candidate.State,
                    candidate.IcpCategory,
                    candidate.InitialEvidence,
                    candidate.SourceUrls.Concat(searchResponse.Sources.Select(s => s.Url)).ToList(),
                    focusOnOutsourcingSignals: false,
                    expectedCountry: targetCountry,
                    result.Trace,
                    runState,
                    ct);
                for (int ti = traceStart; ti < result.Trace.Count; ti++)
                {
                    onTrace?.Invoke(result.Trace[ti]);
                }

                if (!investigated.IsQualifiedTarget)
                {
                    var reason = string.IsNullOrWhiteSpace(investigated.ExclusionReason)
                        ? "Failed quality control / structural relevance verification."
                        : investigated.ExclusionReason;
                    result.ExcludedReasons.Add($"{candidate.CompanyName}: {reason}");
                    LogTrace($"Excluded {candidate.CompanyName}: {reason}");
                    continue;
                }

                var (saved, wasUpdated) = _db.UpsertLead(investigated.Lead);
                result.Leads.Add(saved);
                onLeadSaved?.Invoke(saved);
                if (!wasUpdated) addedCount++;
                LogTrace($"Saved {saved.LeadId}: {saved.CompanyName} | Score {saved.LeadScore}/100 ({saved.LeadPriority}) | Confidence {saved.ResearchConfidence}");
                await Task.Delay(1000, ct);
            }
            catch (GeminiQuotaException qex)
            {
                hitQuotaMidRun = true;
                LogTrace($"Stopped batch early due to Gemini API rate/quota limit: {qex.Message}");
                break;
            }
            catch (Exception ex)
            {
                result.ExcludedReasons.Add($"{candidate.CompanyName}: {ex.Message}");
                LogTrace($"Skipped {candidate.CompanyName} due to research/parsing error: {ex.Message}");
            }
        }

        if (hitQuotaMidRun && result.Leads.Count == 0)
        {
            throw new InvalidOperationException(
                "Gemini API rate/quota limit (429) hit before any lead could finish. Wait 30–60 seconds, lower Target New Leads to 3, or switch to another active model in Settings.");
        }

        result.Success = true;
        result.Summary = hitQuotaMidRun
            ? $"Saved {result.Leads.Count} lead(s) before reaching Gemini Free-tier rate limit. Skipped {result.SkippedDuplicates.Count} duplicate(s), excluded {result.ExcludedReasons.Count} candidate(s)."
            : $"Discovered and verified {result.Leads.Count} lead(s). Skipped {result.SkippedDuplicates.Count} duplicate(s), excluded {result.ExcludedReasons.Count} irrelevant/unverified candidate(s).";
        return result;
    }

    // COMMAND 2: DEEP RESEARCH
    public async Task<CommandExecutionResult> DeepResearchAsync(
        DeepResearchRequest request,
        CancellationToken ct = default)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 2: DEEP RESEARCH" };
        var settings = _config.GetSettings();

        LeadRecord? existing = null;
        if (!string.IsNullOrWhiteSpace(request.LeadId))
        {
            existing = _db.GetById(request.LeadId);
        }

        var companyName = !string.IsNullOrWhiteSpace(request.CompanyName)
            ? request.CompanyName.Trim()
            : existing?.CompanyName ?? string.Empty;
        var website = !string.IsNullOrWhiteSpace(request.Website)
            ? request.Website.Trim()
            : existing?.OfficialWebsite ?? string.Empty;
        var state = !string.IsNullOrWhiteSpace(request.State)
            ? request.State.Trim()
            : existing?.State ?? string.Empty;
        var country = !string.IsNullOrWhiteSpace(request.Country)
            ? NormalizeCountryInput(request.Country)
            : (existing is not null && !string.IsNullOrWhiteSpace(existing.Country) && !existing.Country.Equals("Not Found", StringComparison.OrdinalIgnoreCase)
                ? existing.Country
                : "All Countries");

        if (string.IsNullOrWhiteSpace(companyName) && string.IsNullOrWhiteSpace(website))
        {
            result.Success = false;
            result.Summary = "Provide a company name, website URL, or existing Lead ID for deep research.";
            return result;
        }

        existing ??= _db.FindDuplicate(companyName, website, state);
        if (existing is not null)
        {
            result.Trace.Add($"Matched existing record {existing.LeadId} ({existing.CompanyName}); updating instead of creating duplicate.");
            if (string.IsNullOrWhiteSpace(companyName)) companyName = existing.CompanyName;
            if (string.IsNullOrWhiteSpace(website) || website == "Not Found") website = existing.OfficialWebsite;
            if (string.IsNullOrWhiteSpace(state) || state == "Not Found") state = existing.State;
            if (string.IsNullOrWhiteSpace(request.Country) && !string.IsNullOrWhiteSpace(existing.Country)) country = existing.Country;
        }

        var outcome = await InvestigateAndScoreCompanyAsync(
            settings,
            companyName,
            website,
            country,
            state,
            existing?.CompanyCategory ?? string.Empty,
            existing?.EvidenceSupportingOpportunity ?? string.Empty,
            existing?.SourceUrls ?? new List<string>(),
            focusOnOutsourcingSignals: true,
            expectedCountry: country,
            result.Trace,
            new SearchRunState(),
            ct);

        if (!outcome.IsQualifiedTarget)
        {
            result.Success = false;
            result.ExcludedReasons.Add($"{companyName}: {outcome.ExclusionReason}");
            result.Summary = $"Excluded {companyName}: {outcome.ExclusionReason}";
            return result;
        }

        if (existing is not null)
        {
            outcome.Lead.LeadId = existing.LeadId;
        }

        var (saved, wasUpdated) = _db.UpsertLead(outcome.Lead);
        result.Leads.Add(saved);
        result.Success = true;
        result.Summary = wasUpdated
            ? $"Updated existing lead {saved.LeadId} ({saved.CompanyName}) — Score {saved.LeadScore}/100 ({saved.LeadPriority}), Confidence {saved.ResearchConfidence}."
            : $"Added deeply researched lead {saved.LeadId} ({saved.CompanyName}) — Score {saved.LeadScore}/100 ({saved.LeadPriority}), Confidence {saved.ResearchConfidence}.";
        return result;
    }

    // COMMAND 3: QUALIFY LEADS
    public async Task<CommandExecutionResult> QualifyLeadsAsync(
        QualifyLeadsRequest request,
        CancellationToken ct = default)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 3: QUALIFY LEADS" };
        var settings = _config.GetSettings();
        var allLeads = _db.GetAll();

        List<LeadRecord> targets;
        if (request.LeadIds.Count > 0)
        {
            var idSet = new HashSet<string>(request.LeadIds, StringComparer.OrdinalIgnoreCase);
            targets = allLeads.Where(l => idSet.Contains(l.LeadId)).ToList();
        }
        else if (request.OnlyUnscoredOrLowConfidence)
        {
            targets = allLeads.Where(l =>
                l.LeadScore == 0 ||
                l.ResearchConfidence.Equals("LOW", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        else
        {
            targets = allLeads;
        }

        if (targets.Count == 0)
        {
            result.Success = true;
            result.Summary = "No matching leads found to qualify.";
            return result;
        }

        var systemPrompt = BuildRapSystemInstruction(settings.RapProfile);

        foreach (var lead in targets)
        {
            if (ct.IsCancellationRequested) break;
            result.Trace.Add($"Qualifying {lead.LeadId}: {lead.CompanyName}");

            var websiteSnapshot = await _web.InspectOfficialWebsiteAsync(lead.OfficialWebsite, maxSubpages: 3, ct);
            if (websiteSnapshot.Reachable)
            {
                result.Trace.Add($"Verified website for {lead.CompanyName}: {websiteSnapshot.StatusNote}");
            }

            var qualifyPrompt = $$"""
                Execute COMMAND 3: QUALIFY LEADS using the strict 100-point scoring rubric.
                Do NOT award points without supporting evidence. A low score is preferable to a misleading high score.

                Current Lead Record:
                - Company Name: {{lead.CompanyName}}
                - Official Website: {{lead.OfficialWebsite}}
                - Headquarters / State: {{lead.Headquarters}}, {{lead.State}}
                - Category: {{lead.CompanyCategory}}
                - Description: {{lead.CompanyDescription}}
                - Structural Services: {{lead.StructuralServices}}
                - Project Types: {{lead.ProjectTypes}}
                - Detailing In-House or External: {{lead.DetailingInHouseOrExternal}}
                - Potential Detailing Opportunity: {{lead.PotentialDetailingOpportunity}}
                - Evidence Supporting Opportunity: {{lead.EvidenceSupportingOpportunity}}
                - Decision Maker: {{lead.DecisionMakerName}} ({{lead.DecisionMakerDesignation}}) | LinkedIn: {{lead.LinkedInProfile}}
                - Public Contact: Email={{lead.PublicBusinessEmail}}, Phone={{lead.PublicBusinessPhoneNumber}}
                - Source URLs: {{string.Join(", ", lead.SourceUrls)}}

                Live Official Website Verification:
                {{(websiteSnapshot.Reachable ? websiteSnapshot.CombinedText : websiteSnapshot.StatusNote)}}

                Scoring Rubric (100 points max):
                1. Relevance to structural detailing (0-25)
                2. Structural steel project involvement (0-20)
                3. Potential outsourcing opportunity (0-20)
                4. Company size and project activity (0-15)
                5. Identifiable relevant decision-maker (0-10)
                6. Recent business activity (0-10)

                Return strict JSON:
                {
                  "scoreBreakdown": {
                    "relevanceToStructuralDetailing": 0,
                    "structuralSteelProjectInvolvement": 0,
                    "potentialOutsourcingOpportunity": 0,
                    "companySizeAndProjectActivity": 0,
                    "identifiableRelevantDecisionMaker": 0,
                    "recentBusinessActivity": 0,
                    "scoringNotes": "Evidence-backed explanation of each score"
                  },
                  "researchConfidence": "HIGH | MEDIUM | LOW",
                  "qualityFlags": ["any outdated, uncertain, or verification warnings"],
                  "updatedPotentialDetailingOpportunity": "string or Not Found",
                  "updatedEvidenceSupportingOpportunity": "string or Not Found"
                }
                """;

            var evaluated = await _gemini.ExtractStructuredJsonAsync<QualificationEvaluationDto>(
                settings.GeminiApiKey,
                settings.GeminiModel,
                systemPrompt,
                qualifyPrompt,
                temperature: 0.0,
                ct: ct);

            lead.ScoreBreakdown = evaluated.ScoreBreakdown ?? new ScoreBreakdown();
            lead.ResearchConfidence = evaluated.ResearchConfidence ?? lead.ResearchConfidence;
            if (evaluated.QualityFlags is not null && evaluated.QualityFlags.Count > 0)
            {
                lead.QualityFlags = evaluated.QualityFlags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            if (!string.IsNullOrWhiteSpace(evaluated.UpdatedPotentialDetailingOpportunity) &&
                !evaluated.UpdatedPotentialDetailingOpportunity.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                lead.PotentialDetailingOpportunity = evaluated.UpdatedPotentialDetailingOpportunity;
            }

            if (!string.IsNullOrWhiteSpace(evaluated.UpdatedEvidenceSupportingOpportunity) &&
                !evaluated.UpdatedEvidenceSupportingOpportunity.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                lead.EvidenceSupportingOpportunity = evaluated.UpdatedEvidenceSupportingOpportunity;
            }

            foreach (var u in websiteSnapshot.FetchedUrls)
            {
                if (!lead.SourceUrls.Contains(u, StringComparer.OrdinalIgnoreCase))
                {
                    lead.SourceUrls.Add(u);
                }
            }

            lead.DateResearched = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var (saved, _) = _db.UpsertLead(lead);
            result.Leads.Add(saved);
        }

        result.Success = true;
        result.Summary = $"Qualified {result.Leads.Count} lead(s) using the 100-point rubric and quality-control rules.";
        return result;
    }

    // COMMAND 4: FIND DECISION MAKERS
    public async Task<CommandExecutionResult> FindDecisionMakersAsync(
        FindDecisionMakersRequest request,
        CancellationToken ct = default)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 4: FIND DECISION MAKERS" };
        var settings = _config.GetSettings();

        LeadRecord? existing = null;
        if (!string.IsNullOrWhiteSpace(request.LeadId))
        {
            existing = _db.GetById(request.LeadId);
        }

        var targets = new List<LeadRecord>();
        if (existing is not null)
        {
            targets.Add(existing);
        }
        else if (!string.IsNullOrWhiteSpace(request.CompanyName))
        {
            var found = _db.FindDuplicate(request.CompanyName, request.Website, null);
            if (found is not null)
            {
                targets.Add(found);
            }
            else
            {
                // Run deep research first if this company isn't in DB yet
                var deep = await DeepResearchAsync(new DeepResearchRequest
                {
                    CompanyName = request.CompanyName,
                    Website = request.Website
                }, ct);
                return deep;
            }
        }
        else
        {
            targets = _db.GetAll()
                .Where(l => l.DecisionMakerName.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
                .Take(5)
                .ToList();
        }

        if (targets.Count == 0)
        {
            result.Success = true;
            result.Summary = "All leads already have decision-maker data, or no matching lead was found.";
            return result;
        }

        var systemPrompt = BuildRapSystemInstruction(settings.RapProfile);

        foreach (var lead in targets)
        {
            if (ct.IsCancellationRequested) break;
            result.Trace.Add($"Searching public decision-makers for {lead.LeadId}: {lead.CompanyName}");

            var websiteSnapshot = await _web.InspectOfficialWebsiteAsync(lead.OfficialWebsite, maxSubpages: 4, ct);

            var searchPrompt = $$"""
                Execute COMMAND 4: FIND DECISION MAKERS for this US company:
                Company: {{lead.CompanyName}}
                Website: {{lead.OfficialWebsite}}
                Location: {{lead.Headquarters}}, {{lead.State}}

                Prioritise finding verifiable public leadership/decision-makers in these roles:
                Owner, Founder, CEO, President, Director of Engineering, Engineering Manager,
                Structural Engineering Manager, Project Manager, Detailing Manager, Procurement Manager.

                Also look for:
                - Public LinkedIn profile URLs for those people
                - Public business email addresses and public business phone numbers published on official company pages or press releases

                STRICT RULE: Never invent names, email addresses, or phone numbers. Never guess personal emails. Mark unavailable info as "Not Found".

                Official Website Snapshot (Emails found: {{string.Join(", ", websiteSnapshot.DiscoveredEmails)}}; Phones found: {{string.Join(", ", websiteSnapshot.DiscoveredPhones)}}; LinkedIn links: {{string.Join(", ", websiteSnapshot.DiscoveredLinkedInUrls)}}):
                {{(websiteSnapshot.Reachable ? websiteSnapshot.CombinedText : websiteSnapshot.StatusNote)}}
                """;

            var dmQueries = new[]
            {
                $"\"{lead.CompanyName}\" {lead.Country} {lead.State} owner OR president OR CEO OR \"director of engineering\"",
                $"\"{lead.CompanyName}\" \"detailing manager\" OR \"engineering manager\" OR \"project manager\" linkedin"
            };
            var searchResp = await ExecuteWebSearchAsync(
                settings,
                systemPrompt,
                searchPrompt,
                dmQueries,
                lead.Country,
                temperature: 0.0,
                result.Trace,
                new SearchRunState(),
                ct);

            var extractPrompt = $$"""
                Extract verified public decision-makers and public business contact details from the research below.
                NEVER invent names, LinkedIn URLs, emails, or phone numbers. Use "Not Found" when unavailable.

                Research Findings:
                {{searchResp.Text}}

                Website Emails Discovered: {{string.Join(", ", websiteSnapshot.DiscoveredEmails)}}
                Website Phones Discovered: {{string.Join(", ", websiteSnapshot.DiscoveredPhones)}}
                Grounded URLs: {{string.Join("\n", searchResp.Sources.Select(s => s.Url))}}

                Return strict JSON:
                {
                  "primaryDecisionMaker": {
                    "name": "string or Not Found",
                    "designation": "string or Not Found",
                    "linkedInProfile": "url or Not Found",
                    "publicBusinessEmail": "email or Not Found",
                    "publicBusinessPhone": "phone or Not Found",
                    "sourceUrl": "url or Not Found"
                  },
                  "additionalDecisionMakers": [
                    {
                      "name": "string",
                      "designation": "string",
                      "linkedInProfile": "url or Not Found",
                      "publicBusinessEmail": "email or Not Found",
                      "publicBusinessPhone": "phone or Not Found",
                      "sourceUrl": "url or Not Found"
                    }
                  ],
                  "recommendedDecisionMakerScoreOutOf10": 0
                }
                """;

            var dmResult = await _gemini.ExtractStructuredJsonAsync<DecisionMakersDto>(
                settings.GeminiApiKey,
                settings.GeminiModel,
                systemPrompt,
                extractPrompt,
                temperature: 0.0,
                ct: ct);

            if (dmResult.PrimaryDecisionMaker is not null)
            {
                lead.DecisionMakerName = dmResult.PrimaryDecisionMaker.Name;
                lead.DecisionMakerDesignation = dmResult.PrimaryDecisionMaker.Designation;
                lead.LinkedInProfile = dmResult.PrimaryDecisionMaker.LinkedInProfile;
                lead.PublicBusinessEmail = PreferVerified(
                    dmResult.PrimaryDecisionMaker.PublicBusinessEmail,
                    websiteSnapshot.DiscoveredEmails.FirstOrDefault());
                lead.PublicBusinessPhoneNumber = PreferVerified(
                    dmResult.PrimaryDecisionMaker.PublicBusinessPhone,
                    websiteSnapshot.DiscoveredPhones.FirstOrDefault());
            }

            lead.AdditionalDecisionMakers = dmResult.AdditionalDecisionMakers ?? new List<DecisionMakerInfo>();
            lead.ScoreBreakdown.IdentifiableRelevantDecisionMaker =
                lead.DecisionMakerName.Equals("Not Found", StringComparison.OrdinalIgnoreCase)
                    ? 0
                    : Math.Clamp(dmResult.RecommendedDecisionMakerScoreOutOf10, 1, 10);

            foreach (var u in websiteSnapshot.FetchedUrls.Concat(searchResp.Sources.Select(s => s.Url)))
            {
                if (!string.IsNullOrWhiteSpace(u) && !lead.SourceUrls.Contains(u, StringComparer.OrdinalIgnoreCase))
                {
                    lead.SourceUrls.Add(u);
                }
            }

            lead.DateResearched = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var (saved, _) = _db.UpsertLead(lead);
            result.Leads.Add(saved);
        }

        result.Success = true;
        result.Summary = $"Completed decision-maker research for {result.Leads.Count} company record(s).";
        return result;
    }

    // COMMAND 5: FIND OUTSOURCING OPPORTUNITIES
    public async Task<CommandExecutionResult> FindOutsourcingOpportunitiesAsync(
        FindOutsourcingOpportunitiesRequest request,
        CancellationToken ct = default)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 5: FIND OUTSOURCING OPPORTUNITIES" };
        var settings = _config.GetSettings();
        var targetCount = request.Count <= 0 ? 20 : Math.Clamp(request.Count, 1, 20);
        var targetCountry = NormalizeCountryInput(request.Country);
        var isGlobal = IsGlobalCountry(targetCountry);
        var regions = request.States.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (regions.Count == 0)
        {
            regions = PickUnderrepresentedRegions(targetCountry, 3);
        }

        var regionLabel = regions.Count > 0 ? string.Join(", ", regions) : targetCountry;
        var existingNames = string.Join(", ", _db.GetAll().Take(60).Select(l => l.CompanyName));
        var systemPrompt = BuildRapSystemInstruction(settings.RapProfile, targetCountry);

        var prompt = $$"""
            Execute COMMAND 5: FIND OUTSOURCING OPPORTUNITIES for RAP Technologies (Structural Detailing).
            Target Country: {{targetCountry}}
            Target regions/states/cities: {{regionLabel}}
            Signal Focus: {{(string.IsNullOrWhiteSpace(request.FocusSignal) ? "All demand signals" : request.FocusSignal)}}

            Search specifically for verifiable demand signals indicating a company in {{(isGlobal ? "any target region" : targetCountry)}} may need external structural detailing support:
            - Active job postings for structural steel detailers, Tekla Structures detailers, SDS2 detailers, or structural CAD drafters
            - Expansion of engineering operations or new structural steel fabrication facilities
            - Large commercial/industrial steel project awards or backlog expansion announcements
            - Public announcements seeking engineering/detailing partners or overflow capacity

            Avoid repeating already-known companies if possible: {{(string.IsNullOrEmpty(existingNames) ? "None" : existingNames)}}.
            Provide {{Math.Min(targetCount + 2, 15)}} real companies in {{targetCountry}} with exact evidence and source URLs.
            """;

        var queryTargets = regions.Count > 0 ? regions.Take(3).ToList() : new List<string> { targetCountry };
        var outsourcingQueries = queryTargets
            .Select(st => $"(\"structural steel detailer\" OR \"Tekla detailer\" OR \"steel fabrication expansion\") {st} {(isGlobal ? string.Empty : targetCountry)} {(request.FocusSignal ?? string.Empty)}".Trim())
            .ToList();
        var runState = new SearchRunState();

        var searchResp = await ExecuteWebSearchAsync(
            settings,
            systemPrompt,
            prompt,
            outsourcingQueries,
            targetCountry,
            temperature: 0.1,
            result.Trace,
            runState,
            ct,
            skipGeminiSynthesisOnFallback: true);

        var extractPrompt = $$"""
            Extract companies showing verifiable outsourcing/capacity demand signals into JSON.
            Only include companies explicitly supported by the search findings.

            Search Findings:
            {{searchResp.Text}}

            Grounded URLs:
            {{string.Join("\n", searchResp.Sources.Select(s => $"- {s.Title}: {s.Url}"))}}

            Return JSON:
            {
              "candidates": [
                {
                  "companyName": "string",
                  "officialWebsite": "string or Not Found",
                  "headquarters": "City, State/Region, Country or Not Found",
                  "state": "State or Region name",
                  "country": "Country name (e.g. {{(isGlobal ? "United States, India, Sweden, etc." : targetCountry)}})",
                  "icpCategory": "Priority 1 - Structural Engineering Firms | Priority 2 - Steel Fabrication Companies | Priority 3 - General Contractors | Priority 4 - Potential Outsourcing Partners",
                  "initialEvidence": "Exact demand/hiring/expansion signal found",
                  "sourceUrls": ["url1"]
                }
              ]
            }
            """;

        var parsed = await _gemini.ExtractStructuredJsonAsync<CandidateListDto>(
            settings.GeminiApiKey,
            settings.GeminiModel,
            systemPrompt,
            extractPrompt,
            temperature: 0.0,
            ct: ct);

        int processed = 0;
        var hitQuotaMidRun = false;
        foreach (var candidate in parsed.Candidates)
        {
            if (ct.IsCancellationRequested || processed >= targetCount) break;
            if (string.IsNullOrWhiteSpace(candidate.CompanyName) ||
                candidate.CompanyName.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var existing = _db.FindDuplicate(candidate.CompanyName, candidate.OfficialWebsite, candidate.State, candidate.Headquarters);
            if (existing is not null)
            {
                result.Trace.Add($"Existing lead {existing.LeadId} ({existing.CompanyName}) matched; enriching with new outsourcing signal.");
            }

            try
            {
                var outcome = await InvestigateAndScoreCompanyAsync(
                    settings,
                    candidate.CompanyName,
                    candidate.OfficialWebsite,
                    string.IsNullOrWhiteSpace(candidate.Country) ? targetCountry : candidate.Country,
                    candidate.State,
                    candidate.IcpCategory,
                    candidate.InitialEvidence,
                    candidate.SourceUrls.Concat(searchResp.Sources.Select(s => s.Url)).ToList(),
                    focusOnOutsourcingSignals: true,
                    expectedCountry: targetCountry,
                    result.Trace,
                    runState,
                    ct);

                if (!outcome.IsQualifiedTarget)
                {
                    result.ExcludedReasons.Add($"{candidate.CompanyName}: {outcome.ExclusionReason}");
                    continue;
                }

                var (saved, _) = _db.UpsertLead(outcome.Lead);
                result.Leads.Add(saved);
                processed++;
                await Task.Delay(1200, ct);
            }
            catch (GeminiQuotaException qex)
            {
                hitQuotaMidRun = true;
                result.Trace.Add($"Stopped batch early due to Gemini API rate/quota limit: {qex.Message}");
                break;
            }
            catch (Exception ex)
            {
                result.ExcludedReasons.Add($"{candidate.CompanyName}: {ex.Message}");
                result.Trace.Add($"Skipped {candidate.CompanyName} due to research/parsing error: {ex.Message}");
            }
        }

        if (hitQuotaMidRun && result.Leads.Count == 0)
        {
            throw new InvalidOperationException(
                "Gemini API rate/quota limit (429) hit before any lead could finish. Wait 30–60 seconds, lower Target Count to 3, or check Settings.");
        }

        result.Success = true;
        result.Summary = hitQuotaMidRun
            ? $"Saved {result.Leads.Count} outsourcing prospect(s) before reaching Gemini Free-tier rate limit."
            : $"Identified and evaluated {result.Leads.Count} outsourcing opportunity prospect(s).";
        return result;
    }

    // COMMAND 6: EXPORT LEADS
    public CommandExecutionResult ExportLeads(
        string? minPriority = null,
        string? state = null,
        bool saveFile = true,
        string? country = null)
    {
        var leads = _db.GetAll();

        if (!string.IsNullOrWhiteSpace(country) &&
            !country.Equals("All", StringComparison.OrdinalIgnoreCase) &&
            !country.Equals("All Countries", StringComparison.OrdinalIgnoreCase))
        {
            var normCountry = NormalizeCountryInput(country);
            leads = leads.Where(l => l.Country.Contains(normCountry, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(state) && !state.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            leads = leads.Where(l => l.State.Equals(state.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(minPriority) && !minPriority.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            int minScore = minPriority.ToLowerInvariant() switch
            {
                "high" or "high-priority" or "high-priority prospect" => 80,
                "good" or "good potential" or "good potential prospect" => 60,
                "moderate" or "moderate potential" or "moderate potential prospect" => 40,
                _ => 0
            };
            leads = leads.Where(l => l.LeadScore >= minScore).ToList();
        }

        var csv = _db.ExportCsv(leads);
        var markdown = _db.ExportMarkdownTable(leads);
        string savedPath = string.Empty;

        if (saveFile)
        {
            var fileName = $"rap-leads-export-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
            savedPath = Path.Combine(_db.ExportsDirectory, fileName);
            File.WriteAllText(savedPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        return new CommandExecutionResult
        {
            Command = "COMMAND 6: EXPORT LEADS",
            Success = true,
            Summary = $"Exported {leads.Count} lead(s) into spreadsheet-ready format.",
            Leads = leads,
            ReportMarkdown = markdown,
            ReportPath = savedPath
        };
    }

    // COMMAND 7: WEEKLY MARKET REPORT
    public async Task<CommandExecutionResult> GenerateWeeklyMarketReportAsync(
        WeeklyReportRequest request,
        CancellationToken ct = default)
    {
        var result = new CommandExecutionResult { Command = "COMMAND 7: WEEKLY MARKET REPORT" };
        var settings = _config.GetSettings();
        var allLeads = _db.GetAll();
        var cutoffDate = DateTime.UtcNow.Date.AddDays(-Math.Clamp(request.DaysBack, 1, 90));

        var recentLeads = allLeads.Where(l =>
            DateTime.TryParse(l.DateResearched, out var d) && d.Date >= cutoffDate).ToList();

        var highPriority = allLeads.Count(l => l.LeadScore >= 80);
        var goodPotential = allLeads.Count(l => l.LeadScore is >= 60 and <= 79);
        var moderatePotential = allLeads.Count(l => l.LeadScore is >= 40 and <= 59);
        var lowPriority = allLeads.Count(l => l.LeadScore < 40);

        var byCategory = allLeads
            .GroupBy(l => l.CompanyCategory)
            .Select(g => $"- {g.Key}: {g.Count()}")
            .ToList();

        var byState = allLeads
            .GroupBy(l => l.State)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => $"- {g.Key}: {g.Count()}")
            .ToList();

        var topProspects = allLeads
            .Where(l => l.LeadScore >= 60)
            .Take(15)
            .Select(l =>
                $"- {l.LeadId} | {l.CompanyName} ({l.State}) | {l.CompanyCategory} | Score: {l.LeadScore}/100 ({l.LeadPriority}, Confidence: {l.ResearchConfidence}) | Opportunity: {l.PotentialDetailingOpportunity} | Evidence: {l.EvidenceSupportingOpportunity}")
            .ToList();

        string reportBody;
        if (allLeads.Count == 0)
        {
            reportBody = $"""
                # RAP Technologies – Weekly US Structural Detailing Market Report
                **Date Generated:** {DateTime.UtcNow:yyyy-MM-dd}  
                **Reporting Window:** Last {request.DaysBack} day(s)

                No companies are currently stored in the lead database. Run **COMMAND 1: DISCOVER LEADS** or **COMMAND 2: DEEP RESEARCH** first to populate verified US prospects.
                """;
        }
        else if (!string.IsNullOrWhiteSpace(settings.GeminiApiKey))
        {
            var systemPrompt = BuildRapSystemInstruction(settings.RapProfile);
            var reportPrompt = $$"""
                Execute COMMAND 7: WEEKLY MARKET REPORT for RAP Technologies.
                Summarise ONLY the verified database metrics and leads provided below. Do NOT invent extra companies, numbers, or RAP Technologies capabilities.

                Database Summary:
                - Total leads in database: {{allLeads.Count}}
                - Newly researched in last {{request.DaysBack}} days: {{recentLeads.Count}}
                - High-priority (80-100): {{highPriority}}
                - Good potential (60-79): {{goodPotential}}
                - Moderate potential (40-59): {{moderatePotential}}
                - Low-priority (<40): {{lowPriority}}

                Category Breakdown:
                {{string.Join("\n", byCategory)}}

                Top US States:
                {{string.Join("\n", byState)}}

                Top Qualified Prospects:
                {{(topProspects.Count > 0 ? string.Join("\n", topProspects) : "None >= 60 yet.")}}

                Write a concise, executive-ready Markdown report covering:
                1. Executive Summary & Pipeline Metrics
                2. Newly Discovered & Qualified Leads
                3. Industry & Geographic Patterns Observed
                4. Top Actionable Detailing Opportunities (with evidence)
                5. Recommended Next Research Focus (which US states, ICP tiers, or missing decision-maker gaps to target next)
                """;

            reportBody = await _gemini.GenerateTextAsync(
                settings.GeminiApiKey,
                settings.GeminiModel,
                systemPrompt,
                reportPrompt,
                temperature: 0.2,
                ct: ct);
        }
        else
        {
            reportBody = BuildDeterministicReport(
                request.DaysBack, allLeads, recentLeads, highPriority, goodPotential,
                moderatePotential, lowPriority, byCategory, byState, topProspects);
        }

        string savedPath = string.Empty;
        if (request.SaveToFile)
        {
            var fileName = $"weekly-market-report-{DateTime.UtcNow:yyyyMMdd}.md";
            savedPath = Path.Combine(_db.ExportsDirectory, fileName);
            File.WriteAllText(savedPath, reportBody, Encoding.UTF8);
        }

        result.Success = true;
        result.Leads = recentLeads.Count > 0 ? recentLeads : allLeads.Take(10).ToList();
        result.ReportMarkdown = reportBody;
        result.ReportPath = savedPath;
        result.Summary = $"Generated Weekly Market Report covering {allLeads.Count} total lead(s) ({recentLeads.Count} researched in the last {request.DaysBack} days).";
        return result;
    }

    private async Task<InvestigationOutcome> InvestigateAndScoreCompanyAsync(
        AgentSettings settings,
        string companyName,
        string website,
        string countryHint,
        string state,
        string icpHint,
        string initialEvidence,
        List<string> seedUrls,
        bool focusOnOutsourcingSignals,
        string expectedCountry,
        List<string> trace,
        SearchRunState runState,
        CancellationToken ct)
    {
        var isGlobal = IsGlobalCountry(expectedCountry);
        var effectiveTarget = isGlobal ? "Global" : expectedCountry;
        var systemPrompt = BuildRapSystemInstruction(settings.RapProfile, effectiveTarget);

        // Step A: Direct inspection of official website if available
        var websiteSnapshot = await _web.InspectOfficialWebsiteAsync(website, maxSubpages: 4, ct);
        if (websiteSnapshot.Reachable)
        {
            trace.Add($"Official website verified: {websiteSnapshot.StatusNote}");
        }
        else if (!string.IsNullOrWhiteSpace(website) && !website.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            trace.Add($"Website inspection note for {website}: {websiteSnapshot.StatusNote}");
        }

        // Step B: Web Search / Grounded deep dive
        var deepSearchPrompt = $$"""
            Investigate this company thoroughly for RAP Technologies (Primary service: Structural Detailing; Target Market: {{effectiveTarget}}):
            - Company Name: {{companyName}}
            - Known Website: {{(string.IsNullOrWhiteSpace(website) ? "Not Found" : website)}}
            - Known Country: {{(string.IsNullOrWhiteSpace(countryHint) ? effectiveTarget : countryHint)}}
            - Known State / Region: {{(string.IsNullOrWhiteSpace(state) ? "Unknown" : state)}}
            - ICP Hint: {{(string.IsNullOrWhiteSpace(icpHint) ? "Unknown" : icpHint)}}
            - Initial Evidence: {{(string.IsNullOrWhiteSpace(initialEvidence) ? "None" : initialEvidence)}}

            Investigate across official website, LinkedIn company page, engineering/steel associations, construction publications, and job postings:
            1. Official website URL (if unknown or needs verification) and confirm which country the company operates in{{(isGlobal ? "" : $" (must operate in {expectedCountry})")}}.
            2. Headquarters city, state/region, country, and verifiable company size (mark "Not Found" if not verifiable).
            3. Type of business, main engineering services, structural steel-related services, project types, and industries served.
            4. Evidence of whether structural detailing is performed internally or externally (if evidence exists).
            5. {{(focusOnOutsourcingSignals
                ? "SPECIFIC outsourcing demand signals: hiring structural/Tekla/SDS2 detailers, expansion of engineering operations, new commercial/industrial steel awards, large project workloads, partner announcements."
                : "Signals of potential detailing outsourcing demand: expansion, hiring detailers, steel fabrication growth, large commercial/industrial projects.")}}
            6. Publicly available decision-makers (Owner, Founder, CEO, President, Director of Engineering, Engineering Manager, Structural Engineering Manager, Project Manager, Detailing Manager, Procurement Manager) with public LinkedIn profiles and public business email/phone if published.

            Official Website Snapshot:
            {{(websiteSnapshot.Reachable ? websiteSnapshot.CombinedText : websiteSnapshot.StatusNote)}}

            STRICT RULES:
            - Never invent names, emails, phone numbers, or URLs.
            - Distinguish verified facts from your own opportunity assessment.
            - Exclude general residential/unrelated businesses without structural engineering or steel involvement.
            """;

        var queryCountry = isGlobal ? countryHint : expectedCountry;
        var companyQueries = new[]
        {
            $"\"{companyName}\" {queryCountry} {state} structural steel OR structural engineering".Trim(),
            $"\"{companyName}\" {(focusOnOutsourcingSignals ? "hiring structural detailer OR Tekla OR expansion" : "leadership owner president director engineering")}".Trim()
        };

        var searchResp = await ExecuteWebSearchAsync(
            settings,
            systemPrompt,
            deepSearchPrompt,
            companyQueries,
            queryCountry,
            temperature: 0.1,
            trace,
            runState,
            ct,
            skipGeminiSynthesisOnFallback: true);

        // If website wasn't reachable or wasn't known initially, check if search discovered a better official website URL
        if (!websiteSnapshot.Reachable)
        {
            var discoveredSite = searchResp.Sources
                .Select(s => s.Url)
                .FirstOrDefault(u => !u.Contains("linkedin.com", StringComparison.OrdinalIgnoreCase) &&
                                     !u.Contains("facebook.com", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(discoveredSite) &&
                (string.IsNullOrWhiteSpace(website) || website.Equals("Not Found", StringComparison.OrdinalIgnoreCase)))
            {
                var retrySnapshot = await _web.InspectOfficialWebsiteAsync(discoveredSite, maxSubpages: 3, ct);
                if (retrySnapshot.Reachable)
                {
                    websiteSnapshot = retrySnapshot;
                    trace.Add($"Discovered and verified official website: {retrySnapshot.BaseUrl}");
                }
            }
        }

        // Step C: Structured Extraction & Strict 100-point Scoring
        var allSources = seedUrls
            .Concat(websiteSnapshot.FetchedUrls)
            .Concat(searchResp.Sources.Select(s => s.Url))
            .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var structurePrompt = $$"""
            Synthesize the verified investigation below into a strict JSON lead record.
            Follow every quality control and scoring rule:
            - Mark any unavailable detail as "Not Found". NEVER fabricate names, emails, phones, or URLs.
            - Separate "verifiedFacts" from "opportunityAssessments".
            - Never award high points without concrete evidence.
            - Set isQualifiedTarget=false if the company has NO genuine relevance to structural engineering / structural steel / structural detailing{{(isGlobal ? "" : $" or does NOT operate in {expectedCountry}")}}.

            Company Target: {{companyName}}
            Official Website Snapshot Status: {{websiteSnapshot.StatusNote}}
            Emails Found on Official Website: {{string.Join(", ", websiteSnapshot.DiscoveredEmails)}}
            Phones Found on Official Website: {{string.Join(", ", websiteSnapshot.DiscoveredPhones)}}
            LinkedIn Links Found on Official Website: {{string.Join(", ", websiteSnapshot.DiscoveredLinkedInUrls)}}

            Official Website Text:
            {{(websiteSnapshot.Reachable ? websiteSnapshot.CombinedText : "Unavailable")}}

            Grounded Search Investigation:
            {{searchResp.Text}}

            Available Verified Source URLs:
            {{string.Join("\n", allSources)}}

            Return strict JSON matching this exact schema:
            {
              "isQualifiedTarget": true,
              "exclusionReason": "",
              "companyName": "string",
              "officialWebsite": "https://... or Not Found",
              "headquarters": "City, State/Region or Not Found",
              "state": "State or Region name or Not Found",
              "country": "{{(isGlobal ? "Actual country name" : expectedCountry)}}",
              "companyCategory": "Priority 1 - Structural Engineering Firms | Priority 2 - Steel Fabrication Companies | Priority 3 - General Contractors | Priority 4 - Potential Outsourcing Partners",
              "companyDescription": "string",
              "companySize": "string or Not Found",
              "mainEngineeringServices": "string or Not Found",
              "structuralServices": "string or Not Found",
              "projectTypes": "string or Not Found",
              "industriesServed": "string or Not Found",
              "detailingInHouseOrExternal": "Internal | External | Hybrid | Not Found",
              "potentialDetailingOpportunity": "string or Not Found",
              "evidenceSupportingOpportunity": "string or Not Found",
              "verifiedFacts": ["fact 1", "fact 2"],
              "opportunityAssessments": ["assessment 1"],
              "decisionMakerName": "string or Not Found",
              "decisionMakerDesignation": "string or Not Found",
              "linkedInProfile": "url or Not Found",
              "publicBusinessEmail": "email or Not Found",
              "publicBusinessPhoneNumber": "phone or Not Found",
              "additionalDecisionMakers": [
                {
                  "name": "string",
                  "designation": "string",
                  "linkedInProfile": "url or Not Found",
                  "publicBusinessEmail": "email or Not Found",
                  "publicBusinessPhone": "phone or Not Found",
                  "sourceUrl": "url or Not Found"
                }
              ],
              "scoreBreakdown": {
                "relevanceToStructuralDetailing": 0,
                "structuralSteelProjectInvolvement": 0,
                "potentialOutsourcingOpportunity": 0,
                "companySizeAndProjectActivity": 0,
                "identifiableRelevantDecisionMaker": 0,
                "recentBusinessActivity": 0,
                "scoringNotes": "Evidence-backed breakdown"
              },
              "researchConfidence": "HIGH | MEDIUM | LOW",
              "qualityFlags": ["any caveats or uncertain items"],
              "sourceUrls": ["url1", "url2"]
            }
            """;

        var dto = await _gemini.ExtractStructuredJsonAsync<InvestigatedLeadDto>(
            settings.GeminiApiKey,
            settings.GeminiModel,
            systemPrompt,
            structurePrompt,
            temperature: 0.0,
            ct: ct);

        if (!dto.IsQualifiedTarget)
        {
            return new InvestigationOutcome
            {
                IsQualifiedTarget = false,
                ExclusionReason = dto.ExclusionReason
            };
        }

        var resolvedCountry = NormalizeCountryInput(
            !string.IsNullOrWhiteSpace(dto.Country) && !dto.Country.Equals("Not Found", StringComparison.OrdinalIgnoreCase)
                ? dto.Country
                : (isGlobal ? countryHint : expectedCountry));

        if (!isGlobal && !string.IsNullOrWhiteSpace(resolvedCountry) && !resolvedCountry.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            if (!resolvedCountry.Contains(expectedCountry, StringComparison.OrdinalIgnoreCase) &&
                !expectedCountry.Contains(resolvedCountry, StringComparison.OrdinalIgnoreCase))
            {
                return new InvestigationOutcome
                {
                    IsQualifiedTarget = false,
                    ExclusionReason = $"Company country '{resolvedCountry}' does not match selected target country '{expectedCountry}'."
                };
            }
        }

        var mergedSources = (dto.SourceUrls ?? new List<string>())
            .Concat(allSources)
            .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lead = new LeadRecord
        {
            CompanyName = dto.CompanyName,
            OfficialWebsite = dto.OfficialWebsite,
            Headquarters = dto.Headquarters,
            State = dto.State,
            Country = string.IsNullOrWhiteSpace(resolvedCountry) ? "Not Found" : resolvedCountry,
            CompanyCategory = dto.CompanyCategory,
            CompanyDescription = dto.CompanyDescription,
            CompanySize = dto.CompanySize,
            MainEngineeringServices = dto.MainEngineeringServices,
            StructuralServices = dto.StructuralServices,
            ProjectTypes = dto.ProjectTypes,
            IndustriesServed = dto.IndustriesServed,
            DetailingInHouseOrExternal = dto.DetailingInHouseOrExternal,
            PotentialDetailingOpportunity = dto.PotentialDetailingOpportunity,
            EvidenceSupportingOpportunity = dto.EvidenceSupportingOpportunity,
            VerifiedFacts = dto.VerifiedFacts ?? new List<string>(),
            OpportunityAssessments = dto.OpportunityAssessments ?? new List<string>(),
            DecisionMakerName = dto.DecisionMakerName,
            DecisionMakerDesignation = dto.DecisionMakerDesignation,
            LinkedInProfile = dto.LinkedInProfile,
            PublicBusinessEmail = PreferVerified(dto.PublicBusinessEmail, websiteSnapshot.DiscoveredEmails.FirstOrDefault()),
            PublicBusinessPhoneNumber = PreferVerified(dto.PublicBusinessPhoneNumber, websiteSnapshot.DiscoveredPhones.FirstOrDefault()),
            AdditionalDecisionMakers = dto.AdditionalDecisionMakers ?? new List<DecisionMakerInfo>(),
            ScoreBreakdown = dto.ScoreBreakdown ?? new ScoreBreakdown(),
            ResearchConfidence = dto.ResearchConfidence,
            QualityFlags = dto.QualityFlags ?? new List<string>(),
            SourceUrls = mergedSources,
            DateResearched = DateTime.UtcNow.ToString("yyyy-MM-dd")
        };

        LeadDatabaseService.NormalizeAndEnforceQualityRules(lead);

        return new InvestigationOutcome
        {
            IsQualifiedTarget = true,
            Lead = lead
        };
    }

    private async Task<GroundedSearchResponse> ExecuteWebSearchAsync(
        AgentSettings settings,
        string systemPrompt,
        string researchPrompt,
        IEnumerable<string> fallbackQueries,
        string? targetCountry,
        double temperature,
        List<string> trace,
        SearchRunState runState,
        CancellationToken ct,
        bool skipGeminiSynthesisOnFallback = false)
    {
        var mode = settings.SearchMode ?? "Auto";
        if (!mode.Equals("FreeTierWebSearch", StringComparison.OrdinalIgnoreCase) && !runState.UseFreeTierFallback)
        {
            try
            {
                var grounded = await _gemini.ResearchWithGoogleSearchAsync(
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    systemPrompt,
                    researchPrompt,
                    temperature,
                    ct);
                trace.Add($"Gemini Google Search grounding: {grounded.WebSearchQueries.Count} query(s), {grounded.Sources.Count} source(s).");
                return grounded;
            }
            catch (GeminiQuotaException qex) when (mode.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            {
                runState.UseFreeTierFallback = true;
                trace.Add($"Gemini google_search grounding unavailable on current tier/quota ({qex.Message.Split('\n')[0]}). Switching to live Web Search + Official Website verification...");
            }
        }

        var queryList = fallbackQueries.Where(q => !string.IsNullOrWhiteSpace(q)).Distinct().Take(4).ToList();
        var webResults = await _web.SearchMultipleQueriesAsync(queryList, perQuery: 8, country: targetCountry, ct: ct);
        trace.Add($"Live Web Search executed {queryList.Count} query(s); gathered {webResults.Count} search result(s).");

        var searchContext = webResults.Count > 0
            ? string.Join("\n", webResults.Select(r => $"- Title: {r.Title} | URL: {r.Url} | Snippet: {r.Snippet}"))
            : "No public search snippets returned for these queries. Rely strictly on verifiable official website content if available; otherwise mark missing fields as Not Found.";

        if (skipGeminiSynthesisOnFallback)
        {
            return new GroundedSearchResponse
            {
                Text = searchContext,
                WebSearchQueries = queryList,
                Sources = webResults.Select(r => new GroundedSource { Title = r.Title, Url = r.Url }).ToList()
            };
        }

        var synthesisPrompt = $$"""
            {{researchPrompt}}

            LIVE PUBLIC WEB SEARCH RESULTS (use ONLY verifiable facts from these results and any provided official website snapshot; never invent URLs or facts):
            {{searchContext}}
            """;

        var synthesizedText = await _gemini.GenerateTextAsync(
            settings.GeminiApiKey,
            settings.GeminiModel,
            systemPrompt,
            synthesisPrompt,
            temperature,
            ct);

        return new GroundedSearchResponse
        {
            Text = synthesizedText,
            WebSearchQueries = queryList,
            Sources = webResults.Select(r => new GroundedSource { Title = r.Title, Url = r.Url }).ToList()
        };
    }

    private static List<string> BuildDiscoveryQueries(
        string targetCountry,
        List<string> regions,
        string icpFilter,
        string focusQuery)
    {
        var keywordPart = string.IsNullOrWhiteSpace(focusQuery) ? string.Empty : focusQuery.Trim();
        var icpKeywords = icpFilter switch
        {
            var s when s.Contains("Priority 1", StringComparison.OrdinalIgnoreCase) =>
                "structural engineering consultancy steel design company",
            var s when s.Contains("Priority 2", StringComparison.OrdinalIgnoreCase) =>
                "structural steel fabrication company PEB manufacturer",
            var s when s.Contains("Priority 3", StringComparison.OrdinalIgnoreCase) =>
                "industrial construction EPC steel structure contractor",
            var s when s.Contains("Priority 4", StringComparison.OrdinalIgnoreCase) =>
                "structural steel detailing Tekla engineering services company",
            _ => "structural steel fabrication engineering company"
        };

        var isGlobal = IsGlobalCountry(targetCountry);
        var countryPart = isGlobal ? string.Empty : targetCountry;
        var queries = new List<string>();

        if (regions.Count <= 1 && icpFilter.Contains("All", StringComparison.OrdinalIgnoreCase))
        {
            var r = regions.FirstOrDefault() ?? string.Empty;
            queries.Add($"structural engineering consultancy steel design {r} {countryPart} {keywordPart}".Trim());
            queries.Add($"structural steel fabrication company {r} {countryPart} {keywordPart}".Trim());
            queries.Add($"pre engineered steel building PEB manufacturer {r} {countryPart} {keywordPart}".Trim());
            queries.Add($"structural steel detailing Tekla engineering {r} {countryPart} {keywordPart}".Trim());
            return queries;
        }

        foreach (var region in regions.Take(4))
        {
            queries.Add($"{icpKeywords} {region} {countryPart} {keywordPart}".Trim());
        }

        if (queries.Count == 0)
        {
            queries.Add($"{icpKeywords} {countryPart} {keywordPart}".Trim());
        }

        return queries;
    }

    private sealed class SearchRunState
    {
        public bool UseFreeTierFallback { get; set; }
    }

    private List<string> PickUnderrepresentedRegions(string country, int count)
    {
        if (IsGlobalCountry(country))
        {
            return new List<string> { "United States", "India", "Sweden" };
        }

        if (!DefaultRegionsByCountry.TryGetValue(country, out var regionPool))
        {
            return new List<string> { country };
        }

        var counts = _db.GetAll()
            .Where(l => l.Country.Equals(country, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.State, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        return regionPool
            .OrderBy(s => counts.TryGetValue(s, out var c) ? c : 0)
            .ThenBy(_ => Random.Shared.Next())
            .Take(count)
            .ToList();
    }

    public static string NormalizeCountryInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "United States";
        return raw.Trim().ToLowerInvariant() switch
        {
            "us" or "usa" or "america" or "united states" or "united states of america" => "United States",
            "sweeden" or "sweden" => "Sweden",
            "india" => "India",
            "uk" or "u.k." or "united kingdom" or "britain" or "great britain" => "United Kingdom",
            "uae" or "united arab emirates" => "United Arab Emirates",
            "all" or "all countries" or "global" or "worldwide" => "All Countries",
            _ => raw.Trim()
        };
    }

    private static bool IsGlobalCountry(string? country) =>
        string.IsNullOrWhiteSpace(country) ||
        country.Equals("All Countries", StringComparison.OrdinalIgnoreCase) ||
        country.Equals("Global", StringComparison.OrdinalIgnoreCase) ||
        country.Equals("All", StringComparison.OrdinalIgnoreCase);

    private static string BuildRapSystemInstruction(RapCompanyProfile rap, string? activeTargetCountry = null)
    {
        var marketLabel = !string.IsNullOrWhiteSpace(activeTargetCountry)
            ? activeTargetCountry
            : rap.TargetMarket;

        var sb = new StringBuilder();
        sb.AppendLine($"""
            You are an advanced B2B Lead Research and Business Intelligence Agent working exclusively for {rap.CompanyName}.
            You are NOT a general-purpose chatbot. You operate as a professional B2B market researcher specialising in structural engineering, structural steel fabrication, construction, and engineering outsourcing in {marketLabel}.

            COMPANY CONTEXT:
            - Company: {rap.CompanyName}
            - Location: {rap.Location}
            - Business Type: {rap.BusinessType}
            - Primary Target Service: {rap.PrimaryTargetService}
            - Active Target Market: {marketLabel}
            """);

        if (!string.IsNullOrWhiteSpace(rap.VerifiedSoftwareExpertise))
            sb.AppendLine($"- Verified Software Expertise: {rap.VerifiedSoftwareExpertise}");
        if (!string.IsNullOrWhiteSpace(rap.VerifiedCertifications))
            sb.AppendLine($"- Verified Certifications: {rap.VerifiedCertifications}");
        if (!string.IsNullOrWhiteSpace(rap.VerifiedNotes))
            sb.AppendLine($"- Additional Verified Notes: {rap.VerifiedNotes}");

        sb.AppendLine($"""

            NON-NEGOTIABLE RULES:
            1. NEVER invent RAP Technologies' capabilities, software expertise, certifications, employee strength, project experience, pricing, portfolio, or achievements.
            2. NEVER invent companies, decision-maker names, email addresses, telephone numbers, LinkedIn URLs, or source URLs. Mark unavailable info as "Not Found".
            3. Target market for this run is {marketLabel}. Verify that each company genuinely operates in the requested market.
            4. Do not confuse general residential/unrelated construction companies with structural detailing prospects. Look for concrete evidence of structural engineering, structural steel, or detailing demand.
            5. Clearly distinguish verified facts from opportunity assessments.
            6. Apply the 100-point scoring rubric conservatively: Relevance to structural detailing (25), Structural steel project involvement (20), Potential outsourcing opportunity (20), Company size and project activity (15), Identifiable relevant decision-maker (10), Recent business activity (10).
            7. Quality over quantity. A low score is preferable to a misleading high score. Low-confidence leads must NEVER be classified as High-priority prospects.
            8. Respect website access restrictions and applicable privacy/marketing laws. Never automate outreach.
            """);

        return sb.ToString();
    }

    private static string BuildDeterministicReport(
        int daysBack,
        List<LeadRecord> allLeads,
        List<LeadRecord> recentLeads,
        int high, int good, int moderate, int low,
        List<string> byCategory,
        List<string> byState,
        List<string> topProspects)
    {
        return $"""
            # RAP Technologies – Weekly Market Report
            **Generated:** {DateTime.UtcNow:yyyy-MM-dd} (Last {daysBack} days)

            ## Pipeline Summary
            - **Total Leads in Database:** {allLeads.Count}
            - **Researched in Last {daysBack} Days:** {recentLeads.Count}
            - **High-priority (80–100):** {high}
            - **Good potential (60–79):** {good}
            - **Moderate potential (40–59):** {moderate}
            - **Low-priority (<40):** {low}

            ## Category Distribution
            {(byCategory.Count > 0 ? string.Join("\n", byCategory) : "- None")}

            ## Top US States
            {(byState.Count > 0 ? string.Join("\n", byState) : "- None")}

            ## Top Qualified Prospects
            {(topProspects.Count > 0 ? string.Join("\n", topProspects) : "- No prospects scoring 60+ yet.")}
            """;
    }

    private static string PreferVerified(string llmValue, string? websiteFound)
    {
        if (!string.IsNullOrWhiteSpace(llmValue) && !llmValue.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return llmValue.Trim();
        }

        return string.IsNullOrWhiteSpace(websiteFound) ? "Not Found" : websiteFound.Trim();
    }

    private sealed class InvestigationOutcome
    {
        public bool IsQualifiedTarget { get; set; }
        public string ExclusionReason { get; set; } = string.Empty;
        public LeadRecord Lead { get; set; } = new();
    }

    private sealed class CandidateListDto
    {
        [JsonPropertyName("candidates")]
        public List<CandidateDto> Candidates { get; set; } = new();
    }

    private sealed class CandidateDto
    {
        [JsonPropertyName("companyName")]
        public string CompanyName { get; set; } = string.Empty;

        [JsonPropertyName("officialWebsite")]
        public string OfficialWebsite { get; set; } = "Not Found";

        [JsonPropertyName("headquarters")]
        public string Headquarters { get; set; } = "Not Found";

        [JsonPropertyName("state")]
        public string State { get; set; } = "Not Found";

        [JsonPropertyName("country")]
        public string Country { get; set; } = string.Empty;

        [JsonPropertyName("icpCategory")]
        public string IcpCategory { get; set; } = string.Empty;

        [JsonPropertyName("initialEvidence")]
        public string InitialEvidence { get; set; } = string.Empty;

        [JsonPropertyName("sourceUrls")]
        public List<string> SourceUrls { get; set; } = new();
    }

    private sealed class QualificationEvaluationDto
    {
        [JsonPropertyName("scoreBreakdown")]
        public ScoreBreakdown? ScoreBreakdown { get; set; }

        [JsonPropertyName("researchConfidence")]
        public string? ResearchConfidence { get; set; }

        [JsonPropertyName("qualityFlags")]
        public List<string>? QualityFlags { get; set; }

        [JsonPropertyName("updatedPotentialDetailingOpportunity")]
        public string? UpdatedPotentialDetailingOpportunity { get; set; }

        [JsonPropertyName("updatedEvidenceSupportingOpportunity")]
        public string? UpdatedEvidenceSupportingOpportunity { get; set; }
    }

    private sealed class DecisionMakersDto
    {
        [JsonPropertyName("primaryDecisionMaker")]
        public DecisionMakerInfo? PrimaryDecisionMaker { get; set; }

        [JsonPropertyName("additionalDecisionMakers")]
        public List<DecisionMakerInfo>? AdditionalDecisionMakers { get; set; }

        [JsonPropertyName("recommendedDecisionMakerScoreOutOf10")]
        public int RecommendedDecisionMakerScoreOutOf10 { get; set; }
    }

    private sealed class InvestigatedLeadDto
    {
        [JsonPropertyName("isQualifiedTarget")]
        public bool IsQualifiedTarget { get; set; }

        [JsonPropertyName("isQualifiedUnitedStatesTarget")]
        public bool? LegacyIsQualifiedUnitedStatesTarget { set { if (value.HasValue) IsQualifiedTarget = value.Value; } }

        [JsonPropertyName("exclusionReason")]
        public string ExclusionReason { get; set; } = string.Empty;

        [JsonPropertyName("companyName")]
        public string CompanyName { get; set; } = "Not Found";

        [JsonPropertyName("officialWebsite")]
        public string OfficialWebsite { get; set; } = "Not Found";

        [JsonPropertyName("headquarters")]
        public string Headquarters { get; set; } = "Not Found";

        [JsonPropertyName("state")]
        public string State { get; set; } = "Not Found";

        [JsonPropertyName("country")]
        public string Country { get; set; } = "United States";

        [JsonPropertyName("companyCategory")]
        public string CompanyCategory { get; set; } = "Not Found";

        [JsonPropertyName("companyDescription")]
        public string CompanyDescription { get; set; } = "Not Found";

        [JsonPropertyName("companySize")]
        public string CompanySize { get; set; } = "Not Found";

        [JsonPropertyName("mainEngineeringServices")]
        public string MainEngineeringServices { get; set; } = "Not Found";

        [JsonPropertyName("structuralServices")]
        public string StructuralServices { get; set; } = "Not Found";

        [JsonPropertyName("projectTypes")]
        public string ProjectTypes { get; set; } = "Not Found";

        [JsonPropertyName("industriesServed")]
        public string IndustriesServed { get; set; } = "Not Found";

        [JsonPropertyName("detailingInHouseOrExternal")]
        public string DetailingInHouseOrExternal { get; set; } = "Not Found";

        [JsonPropertyName("potentialDetailingOpportunity")]
        public string PotentialDetailingOpportunity { get; set; } = "Not Found";

        [JsonPropertyName("evidenceSupportingOpportunity")]
        public string EvidenceSupportingOpportunity { get; set; } = "Not Found";

        [JsonPropertyName("verifiedFacts")]
        public List<string>? VerifiedFacts { get; set; }

        [JsonPropertyName("opportunityAssessments")]
        public List<string>? OpportunityAssessments { get; set; }

        [JsonPropertyName("decisionMakerName")]
        public string DecisionMakerName { get; set; } = "Not Found";

        [JsonPropertyName("decisionMakerDesignation")]
        public string DecisionMakerDesignation { get; set; } = "Not Found";

        [JsonPropertyName("linkedInProfile")]
        public string LinkedInProfile { get; set; } = "Not Found";

        [JsonPropertyName("publicBusinessEmail")]
        public string PublicBusinessEmail { get; set; } = "Not Found";

        [JsonPropertyName("publicBusinessPhoneNumber")]
        public string PublicBusinessPhoneNumber { get; set; } = "Not Found";

        [JsonPropertyName("additionalDecisionMakers")]
        public List<DecisionMakerInfo>? AdditionalDecisionMakers { get; set; }

        [JsonPropertyName("scoreBreakdown")]
        public ScoreBreakdown? ScoreBreakdown { get; set; }

        [JsonPropertyName("researchConfidence")]
        public string ResearchConfidence { get; set; } = "LOW";

        [JsonPropertyName("qualityFlags")]
        public List<string>? QualityFlags { get; set; }

        [JsonPropertyName("sourceUrls")]
        public List<string>? SourceUrls { get; set; }
    }
}
