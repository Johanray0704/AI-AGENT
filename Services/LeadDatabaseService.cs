using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RapLeadAgent.Models;

namespace RapLeadAgent.Services;

public sealed partial class LeadDatabaseService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> LegalSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "inc", "incorporated", "llc", "l.l.c", "corp", "corporation",
        "co", "company", "ltd", "limited", "lp", "llp", "pllc", "pc", "group"
    };

    private readonly string _dbPath;
    private readonly string _exportsDir;
    private readonly object _lock = new();
    private List<LeadRecord> _leads;

    public LeadDatabaseService(string baseDir, string? dataRootDir = null)
    {
        var root = string.IsNullOrWhiteSpace(dataRootDir) ? baseDir : dataRootDir;
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        _exportsDir = Path.Combine(root, "exports");
        Directory.CreateDirectory(_exportsDir);
        _dbPath = Path.Combine(dataDir, "leads.json");
        _leads = LoadInternal();
    }

    public string ExportsDirectory => _exportsDir;

    public List<LeadRecord> GetAll()
    {
        lock (_lock)
        {
            return _leads
                .OrderByDescending(l => l.LeadScore)
                .ThenByDescending(l => l.DateResearched, StringComparer.Ordinal)
                .ToList();
        }
    }

    public LeadRecord? GetById(string leadId)
    {
        if (string.IsNullOrWhiteSpace(leadId)) return null;
        lock (_lock)
        {
            return _leads.FirstOrDefault(l =>
                l.LeadId.Equals(leadId.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public LeadRecord? FindDuplicate(string? companyName, string? website, string? state, string? headquarters = null)
    {
        var domain = NormalizeDomain(website);
        var normName = NormalizeCompanyName(companyName);
        var normState = NormalizeText(state);
        var normHq = NormalizeText(headquarters);

        lock (_lock)
        {
            if (!string.IsNullOrEmpty(domain))
            {
                var byDomain = _leads.FirstOrDefault(l =>
                {
                    var existingDomain = !string.IsNullOrEmpty(l.NormalizedDomain)
                        ? l.NormalizedDomain
                        : NormalizeDomain(l.OfficialWebsite);
                    return !string.IsNullOrEmpty(existingDomain) &&
                           existingDomain.Equals(domain, StringComparison.OrdinalIgnoreCase);
                });
                if (byDomain is not null) return byDomain;
            }

            if (!string.IsNullOrEmpty(normName))
            {
                var byName = _leads.FirstOrDefault(l =>
                {
                    var existingName = NormalizeCompanyName(l.CompanyName);
                    if (!existingName.Equals(normName, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    var existingState = NormalizeText(l.State);
                    if (string.IsNullOrEmpty(normState) || normState == "not found" ||
                        string.IsNullOrEmpty(existingState) || existingState == "not found")
                    {
                        return true;
                    }

                    if (existingState.Equals(normState, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    var existingHq = NormalizeText(l.Headquarters);
                    return !string.IsNullOrEmpty(normHq) && normHq != "not found" &&
                           existingHq.Equals(normHq, StringComparison.OrdinalIgnoreCase);
                });

                if (byName is not null) return byName;
            }

            return null;
        }
    }

    public (LeadRecord SavedLead, bool WasUpdated) UpsertLead(LeadRecord candidate)
    {
        NormalizeAndEnforceQualityRules(candidate);

        lock (_lock)
        {
            LeadRecord? existing = null;
            if (!string.IsNullOrWhiteSpace(candidate.LeadId))
            {
                existing = _leads.FirstOrDefault(l =>
                    l.LeadId.Equals(candidate.LeadId, StringComparison.OrdinalIgnoreCase));
            }

            existing ??= FindDuplicateInternal(candidate.CompanyName, candidate.OfficialWebsite, candidate.State, candidate.Headquarters);

            if (existing is not null)
            {
                candidate.LeadId = existing.LeadId;
                candidate.CreatedAtUtc = existing.CreatedAtUtc;
                candidate.UpdatedAtUtc = DateTime.UtcNow.ToString("o");

                // Merge source URLs without losing earlier verified sources
                var mergedUrls = existing.SourceUrls
                    .Concat(candidate.SourceUrls)
                    .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                candidate.SourceUrls = mergedUrls;

                // Preserve non-"Not Found" contact details if new run missed them
                candidate.PublicBusinessEmail = PreferKnown(candidate.PublicBusinessEmail, existing.PublicBusinessEmail);
                candidate.PublicBusinessPhoneNumber = PreferKnown(candidate.PublicBusinessPhoneNumber, existing.PublicBusinessPhoneNumber);
                candidate.LinkedInProfile = PreferKnown(candidate.LinkedInProfile, existing.LinkedInProfile);
                candidate.DecisionMakerName = PreferKnown(candidate.DecisionMakerName, existing.DecisionMakerName);
                candidate.DecisionMakerDesignation = PreferKnown(candidate.DecisionMakerDesignation, existing.DecisionMakerDesignation);

                var index = _leads.IndexOf(existing);
                _leads[index] = candidate;
                SaveInternal();
                return (candidate, true);
            }

            candidate.LeadId = GenerateNextLeadIdInternal();
            candidate.CreatedAtUtc = DateTime.UtcNow.ToString("o");
            candidate.UpdatedAtUtc = candidate.CreatedAtUtc;
            _leads.Add(candidate);
            SaveInternal();
            return (candidate, false);
        }
    }

    public bool DeleteLead(string leadId)
    {
        if (string.IsNullOrWhiteSpace(leadId)) return false;
        lock (_lock)
        {
            var removed = _leads.RemoveAll(l =>
                l.LeadId.Equals(leadId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveInternal();
                return true;
            }
            return false;
        }
    }

    public static void NormalizeAndEnforceQualityRules(LeadRecord lead)
    {
        lead.CompanyName = OrNotFound(lead.CompanyName);
        lead.OfficialWebsite = OrNotFound(lead.OfficialWebsite);
        lead.Headquarters = OrNotFound(lead.Headquarters);
        lead.State = OrNotFound(lead.State);
        lead.Country = string.IsNullOrWhiteSpace(lead.Country) ? "United States" : lead.Country.Trim();
        lead.CompanyCategory = OrNotFound(lead.CompanyCategory);
        lead.CompanyDescription = OrNotFound(lead.CompanyDescription);
        lead.StructuralServices = OrNotFound(lead.StructuralServices);
        lead.ProjectTypes = OrNotFound(lead.ProjectTypes);
        lead.PotentialDetailingOpportunity = OrNotFound(lead.PotentialDetailingOpportunity);
        lead.EvidenceSupportingOpportunity = OrNotFound(lead.EvidenceSupportingOpportunity);
        lead.DecisionMakerName = OrNotFound(lead.DecisionMakerName);
        lead.DecisionMakerDesignation = OrNotFound(lead.DecisionMakerDesignation);
        lead.LinkedInProfile = OrNotFound(lead.LinkedInProfile);
        lead.PublicBusinessEmail = OrNotFound(lead.PublicBusinessEmail);
        lead.PublicBusinessPhoneNumber = OrNotFound(lead.PublicBusinessPhoneNumber);
        lead.CompanySize = OrNotFound(lead.CompanySize);
        lead.MainEngineeringServices = OrNotFound(lead.MainEngineeringServices);
        lead.IndustriesServed = OrNotFound(lead.IndustriesServed);
        lead.DetailingInHouseOrExternal = OrNotFound(lead.DetailingInHouseOrExternal);

        if (string.IsNullOrWhiteSpace(lead.DateResearched))
        {
            lead.DateResearched = DateTime.UtcNow.ToString("yyyy-MM-dd");
        }

        lead.NormalizedDomain = NormalizeDomain(lead.OfficialWebsite);
        lead.SourceUrls = lead.SourceUrls
            .Where(u => !string.IsNullOrWhiteSpace(u) && !u.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        lead.QualityFlags ??= new List<string>();
        lead.VerifiedFacts ??= new List<string>();
        lead.OpportunityAssessments ??= new List<string>();
        lead.AdditionalDecisionMakers ??= new List<DecisionMakerInfo>();

        lead.ScoreBreakdown ??= new ScoreBreakdown();
        lead.ScoreBreakdown.ClampAll();
        lead.LeadScore = lead.ScoreBreakdown.Total;

        var conf = (lead.ResearchConfidence ?? "LOW").Trim().ToUpperInvariant();
        lead.ResearchConfidence = conf is "HIGH" or "MEDIUM" or "LOW" ? conf : "LOW";

        // If no identifiable decision-maker was found, do not allow decision-maker points
        if (lead.DecisionMakerName.Equals("Not Found", StringComparison.OrdinalIgnoreCase) &&
            lead.ScoreBreakdown.IdentifiableRelevantDecisionMaker > 0)
        {
            lead.ScoreBreakdown.IdentifiableRelevantDecisionMaker = 0;
            lead.LeadScore = lead.ScoreBreakdown.Total;
        }

        // Section 10: Do not classify low-confidence leads as high-priority qualified prospects
        if (lead.ResearchConfidence == "LOW" && lead.LeadScore >= 60)
        {
            lead.LeadScore = 59;
            const string flag = "Low confidence: score and priority capped at Moderate (59) until verified by multiple reliable sources.";
            if (!lead.QualityFlags.Contains(flag, StringComparer.OrdinalIgnoreCase))
            {
                lead.QualityFlags.Add(flag);
            }
        }

        if (lead.SourceUrls.Count == 0)
        {
            lead.ResearchConfidence = "LOW";
            if (lead.LeadScore >= 60)
            {
                lead.LeadScore = 59;
            }
            const string noSourceFlag = "No verified source URLs attached; confidence set to LOW.";
            if (!lead.QualityFlags.Contains(noSourceFlag, StringComparer.OrdinalIgnoreCase))
            {
                lead.QualityFlags.Add(noSourceFlag);
            }
        }

        lead.LeadPriority = InterpretScore(lead.LeadScore);
    }

    public static string InterpretScore(int score) => score switch
    {
        >= 80 => "High-priority prospect",
        >= 60 => "Good potential prospect",
        >= 40 => "Moderate potential prospect",
        _ => "Low-priority prospect"
    };

    public static string NormalizeDomain(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var candidate = url.Trim();
        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return string.Empty;
        }

        var host = uri.Host.ToLowerInvariant().Trim();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        return host;
    }

    public static string NormalizeCompanyName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var cleaned = NonAlphaNumericRegex().Replace(name.ToLowerInvariant(), " ");
        var tokens = cleaned
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !LegalSuffixes.Contains(t))
            .ToArray();

        return string.Join(' ', tokens);
    }

    public string ExportCsv(IEnumerable<LeadRecord> leads)
    {
        var sb = new StringBuilder();
        var headers = new[]
        {
            "Lead ID",
            "Company name",
            "Official website",
            "Headquarters",
            "State",
            "Country",
            "Company category",
            "Company description",
            "Structural services",
            "Project types",
            "Potential detailing opportunity",
            "Evidence supporting the opportunity",
            "Decision-maker name",
            "Decision-maker designation",
            "LinkedIn profile",
            "Public business email",
            "Public business phone number",
            "Lead score out of 100",
            "Lead priority",
            "Research confidence",
            "Source URLs",
            "Date researched"
        };

        sb.AppendLine(string.Join(",", headers.Select(EscapeCsv)));

        foreach (var l in leads)
        {
            var row = new[]
            {
                l.LeadId,
                l.CompanyName,
                l.OfficialWebsite,
                l.Headquarters,
                l.State,
                l.Country,
                l.CompanyCategory,
                l.CompanyDescription,
                l.StructuralServices,
                l.ProjectTypes,
                l.PotentialDetailingOpportunity,
                l.EvidenceSupportingOpportunity,
                l.DecisionMakerName,
                l.DecisionMakerDesignation,
                l.LinkedInProfile,
                l.PublicBusinessEmail,
                l.PublicBusinessPhoneNumber,
                l.LeadScore.ToString(),
                l.LeadPriority,
                l.ResearchConfidence,
                l.SourceUrls.Count > 0 ? string.Join(" | ", l.SourceUrls) : "Not Found",
                l.DateResearched
            };
            sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
        }

        return sb.ToString();
    }

    public string ExportMarkdownTable(IEnumerable<LeadRecord> leads)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Lead ID | Company name | Official website | Headquarters | State | Country | Company category | Company description | Structural services | Project types | Potential detailing opportunity | Evidence supporting the opportunity | Decision-maker name | Decision-maker designation | LinkedIn profile | Public business email | Public business phone number | Lead score out of 100 | Lead priority | Research confidence | Source URLs | Date researched |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");

        foreach (var l in leads)
        {
            var cells = new[]
            {
                l.LeadId, l.CompanyName, l.OfficialWebsite, l.Headquarters, l.State, l.Country,
                l.CompanyCategory, l.CompanyDescription, l.StructuralServices, l.ProjectTypes,
                l.PotentialDetailingOpportunity, l.EvidenceSupportingOpportunity,
                l.DecisionMakerName, l.DecisionMakerDesignation, l.LinkedInProfile,
                l.PublicBusinessEmail, l.PublicBusinessPhoneNumber, l.LeadScore.ToString(),
                l.LeadPriority, l.ResearchConfidence,
                l.SourceUrls.Count > 0 ? string.Join("; ", l.SourceUrls) : "Not Found",
                l.DateResearched
            };
            sb.AppendLine("| " + string.Join(" | ", cells.Select(EscapeMarkdownCell)) + " |");
        }

        return sb.ToString();
    }

    private LeadRecord? FindDuplicateInternal(string? companyName, string? website, string? state, string? headquarters)
    {
        var domain = NormalizeDomain(website);
        var normName = NormalizeCompanyName(companyName);
        var normState = NormalizeText(state);
        var normHq = NormalizeText(headquarters);

        if (!string.IsNullOrEmpty(domain))
        {
            var byDomain = _leads.FirstOrDefault(l =>
            {
                var existingDomain = !string.IsNullOrEmpty(l.NormalizedDomain)
                    ? l.NormalizedDomain
                    : NormalizeDomain(l.OfficialWebsite);
                return !string.IsNullOrEmpty(existingDomain) &&
                       existingDomain.Equals(domain, StringComparison.OrdinalIgnoreCase);
            });
            if (byDomain is not null) return byDomain;
        }

        if (!string.IsNullOrEmpty(normName))
        {
            return _leads.FirstOrDefault(l =>
            {
                var existingName = NormalizeCompanyName(l.CompanyName);
                if (!existingName.Equals(normName, StringComparison.OrdinalIgnoreCase)) return false;

                var existingState = NormalizeText(l.State);
                if (string.IsNullOrEmpty(normState) || normState == "not found" ||
                    string.IsNullOrEmpty(existingState) || existingState == "not found")
                {
                    return true;
                }

                if (existingState.Equals(normState, StringComparison.OrdinalIgnoreCase)) return true;
                var existingHq = NormalizeText(l.Headquarters);
                return !string.IsNullOrEmpty(normHq) && normHq != "not found" &&
                       existingHq.Equals(normHq, StringComparison.OrdinalIgnoreCase);
            });
        }

        return null;
    }

    private string GenerateNextLeadIdInternal()
    {
        int maxNum = 0;
        foreach (var lead in _leads)
        {
            if (lead.LeadId.StartsWith("RAP-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(lead.LeadId[4..], out int num) &&
                num > maxNum)
            {
                maxNum = num;
            }
        }

        return $"RAP-{(maxNum + 1):D4}";
    }

    private List<LeadRecord> LoadInternal()
    {
        if (!File.Exists(_dbPath)) return new List<LeadRecord>();

        try
        {
            var json = File.ReadAllText(_dbPath);
            var list = JsonSerializer.Deserialize<List<LeadRecord>>(json, JsonOptions) ?? new List<LeadRecord>();
            foreach (var item in list)
            {
                NormalizeAndEnforceQualityRules(item);
            }
            return list;
        }
        catch
        {
            return new List<LeadRecord>();
        }
    }

    private void SaveInternal()
    {
        var json = JsonSerializer.Serialize(_leads, JsonOptions);
        var tmpPath = _dbPath + ".tmp";
        File.WriteAllText(tmpPath, json, Encoding.UTF8);
        File.Move(tmpPath, _dbPath, overwrite: true);
    }

    private static string PreferKnown(string current, string previous)
    {
        if (!string.IsNullOrWhiteSpace(current) &&
            !current.Equals("Not Found", StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        return string.IsNullOrWhiteSpace(previous) ? "Not Found" : previous;
    }

    private static string OrNotFound(string? val) =>
        string.IsNullOrWhiteSpace(val) ? "Not Found" : val.Trim();

    private static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string EscapeCsv(string? value)
    {
        var s = value ?? string.Empty;
        // Neutralize CSV formula injection if opened in Excel
        if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@'))
        {
            s = "'" + s;
        }

        if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
        {
            return $"\"{s.Replace("\"", "\"\"")}\"";
        }

        return s;
    }

    private static string EscapeMarkdownCell(string? value) =>
        (value ?? "Not Found")
            .Replace("|", "\\|")
            .Replace("\r\n", " ")
            .Replace("\n", " ");

    [GeneratedRegex(@"[^a-z0-9\s]")]
    private static partial Regex NonAlphaNumericRegex();
}
