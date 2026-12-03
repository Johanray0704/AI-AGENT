using System.Text.Json.Serialization;

namespace RapLeadAgent.Models;

public sealed class ScoreBreakdown
{
    [JsonPropertyName("relevanceToStructuralDetailing")]
    public int RelevanceToStructuralDetailing { get; set; } // 0 - 25

    [JsonPropertyName("structuralSteelProjectInvolvement")]
    public int StructuralSteelProjectInvolvement { get; set; } // 0 - 20

    [JsonPropertyName("potentialOutsourcingOpportunity")]
    public int PotentialOutsourcingOpportunity { get; set; } // 0 - 20

    [JsonPropertyName("companySizeAndProjectActivity")]
    public int CompanySizeAndProjectActivity { get; set; } // 0 - 15

    [JsonPropertyName("identifiableRelevantDecisionMaker")]
    public int IdentifiableRelevantDecisionMaker { get; set; } // 0 - 10

    [JsonPropertyName("recentBusinessActivity")]
    public int RecentBusinessActivity { get; set; } // 0 - 10

    [JsonPropertyName("scoringNotes")]
    public string ScoringNotes { get; set; } = string.Empty;

    [JsonIgnore]
    public int Total =>
        Math.Clamp(RelevanceToStructuralDetailing, 0, 25) +
        Math.Clamp(StructuralSteelProjectInvolvement, 0, 20) +
        Math.Clamp(PotentialOutsourcingOpportunity, 0, 20) +
        Math.Clamp(CompanySizeAndProjectActivity, 0, 15) +
        Math.Clamp(IdentifiableRelevantDecisionMaker, 0, 10) +
        Math.Clamp(RecentBusinessActivity, 0, 10);

    public void ClampAll()
    {
        RelevanceToStructuralDetailing = Math.Clamp(RelevanceToStructuralDetailing, 0, 25);
        StructuralSteelProjectInvolvement = Math.Clamp(StructuralSteelProjectInvolvement, 0, 20);
        PotentialOutsourcingOpportunity = Math.Clamp(PotentialOutsourcingOpportunity, 0, 20);
        CompanySizeAndProjectActivity = Math.Clamp(CompanySizeAndProjectActivity, 0, 15);
        IdentifiableRelevantDecisionMaker = Math.Clamp(IdentifiableRelevantDecisionMaker, 0, 10);
        RecentBusinessActivity = Math.Clamp(RecentBusinessActivity, 0, 10);
    }
}

public sealed class DecisionMakerInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "Not Found";

    [JsonPropertyName("designation")]
    public string Designation { get; set; } = "Not Found";

    [JsonPropertyName("linkedInProfile")]
    public string LinkedInProfile { get; set; } = "Not Found";

    [JsonPropertyName("publicBusinessEmail")]
    public string PublicBusinessEmail { get; set; } = "Not Found";

    [JsonPropertyName("publicBusinessPhone")]
    public string PublicBusinessPhone { get; set; } = "Not Found";

    [JsonPropertyName("sourceUrl")]
    public string SourceUrl { get; set; } = "Not Found";
}

public sealed class LeadRecord
{
    // Exact 22 Lead Database Output Fields (Section 9)
    [JsonPropertyName("leadId")]
    public string LeadId { get; set; } = string.Empty;

    [JsonPropertyName("companyName")]
    public string CompanyName { get; set; } = "Not Found";

    [JsonPropertyName("officialWebsite")]
    public string OfficialWebsite { get; set; } = "Not Found";

    [JsonPropertyName("headquarters")]
    public string Headquarters { get; set; } = "Not Found";

    [JsonPropertyName("state")]
    public string State { get; set; } = "Not Found";

    [JsonPropertyName("country")]
    public string Country { get; set; } = "Not Found";

    [JsonPropertyName("companyCategory")]
    public string CompanyCategory { get; set; } = "Not Found";

    [JsonPropertyName("companyDescription")]
    public string CompanyDescription { get; set; } = "Not Found";

    [JsonPropertyName("structuralServices")]
    public string StructuralServices { get; set; } = "Not Found";

    [JsonPropertyName("projectTypes")]
    public string ProjectTypes { get; set; } = "Not Found";

    [JsonPropertyName("potentialDetailingOpportunity")]
    public string PotentialDetailingOpportunity { get; set; } = "Not Found";

    [JsonPropertyName("evidenceSupportingOpportunity")]
    public string EvidenceSupportingOpportunity { get; set; } = "Not Found";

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

    [JsonPropertyName("leadScore")]
    public int LeadScore { get; set; }

    [JsonPropertyName("leadPriority")]
    public string LeadPriority { get; set; } = "Low-priority prospect";

    [JsonPropertyName("researchConfidence")]
    public string ResearchConfidence { get; set; } = "LOW";

    [JsonPropertyName("sourceUrls")]
    public List<string> SourceUrls { get; set; } = new();

    [JsonPropertyName("dateResearched")]
    public string DateResearched { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd");

    // Additional structured investigation fields (Sections 5, 6, 7, 8, 10)
    [JsonPropertyName("companySize")]
    public string CompanySize { get; set; } = "Not Found";

    [JsonPropertyName("mainEngineeringServices")]
    public string MainEngineeringServices { get; set; } = "Not Found";

    [JsonPropertyName("industriesServed")]
    public string IndustriesServed { get; set; } = "Not Found";

    [JsonPropertyName("detailingInHouseOrExternal")]
    public string DetailingInHouseOrExternal { get; set; } = "Not Found";

    [JsonPropertyName("verifiedFacts")]
    public List<string> VerifiedFacts { get; set; } = new();

    [JsonPropertyName("opportunityAssessments")]
    public List<string> OpportunityAssessments { get; set; } = new();

    [JsonPropertyName("additionalDecisionMakers")]
    public List<DecisionMakerInfo> AdditionalDecisionMakers { get; set; } = new();

    [JsonPropertyName("scoreBreakdown")]
    public ScoreBreakdown ScoreBreakdown { get; set; } = new();

    [JsonPropertyName("qualityFlags")]
    public List<string> QualityFlags { get; set; } = new();

    [JsonPropertyName("normalizedDomain")]
    public string NormalizedDomain { get; set; } = string.Empty;

    [JsonPropertyName("createdAtUtc")]
    public string CreatedAtUtc { get; set; } = DateTime.UtcNow.ToString("o");

    [JsonPropertyName("updatedAtUtc")]
    public string UpdatedAtUtc { get; set; } = DateTime.UtcNow.ToString("o");
}

public sealed class RapCompanyProfile
{
    [JsonPropertyName("companyName")]
    public string CompanyName { get; set; } = "RAP Technologies";

    [JsonPropertyName("location")]
    public string Location { get; set; } = "Pondicherry, India";

    [JsonPropertyName("businessType")]
    public string BusinessType { get; set; } = "Engineering and technology services";

    [JsonPropertyName("primaryTargetService")]
    public string PrimaryTargetService { get; set; } = "Structural Detailing";

    [JsonPropertyName("targetMarket")]
    public string TargetMarket { get; set; } = "Global (User-Selected Countries)";

    // Optional verified capabilities the user may supply explicitly (never fabricated)
    [JsonPropertyName("verifiedSoftwareExpertise")]
    public string VerifiedSoftwareExpertise { get; set; } = string.Empty;

    [JsonPropertyName("verifiedCertifications")]
    public string VerifiedCertifications { get; set; } = string.Empty;

    [JsonPropertyName("verifiedNotes")]
    public string VerifiedNotes { get; set; } = string.Empty;
}

public sealed class AgentSettings
{
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;

    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";

    [JsonPropertyName("searchMode")]
    public string SearchMode { get; set; } = "Auto";

    [JsonPropertyName("rapProfile")]
    public RapCompanyProfile RapProfile { get; set; } = new();
}

public sealed class AgentSettingsView
{
    [JsonPropertyName("hasApiKey")]
    public bool HasApiKey { get; set; }

    [JsonPropertyName("maskedApiKey")]
    public string MaskedApiKey { get; set; } = string.Empty;

    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";

    [JsonPropertyName("searchMode")]
    public string SearchMode { get; set; } = "Auto";

    [JsonPropertyName("rapProfile")]
    public RapCompanyProfile RapProfile { get; set; } = new();
}

public sealed class DiscoverLeadsRequest
{
    [JsonPropertyName("country")]
    public string Country { get; set; } = "United States";

    [JsonPropertyName("states")]
    public List<string> States { get; set; } = new();

    [JsonPropertyName("icpCategory")]
    public string IcpCategory { get; set; } = "All Priorities";

    [JsonPropertyName("focusQuery")]
    public string FocusQuery { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; } = 0; // 0 = auto-discover all available leads in selected state/region
}

public sealed class DeepResearchRequest
{
    [JsonPropertyName("companyName")]
    public string CompanyName { get; set; } = string.Empty;

    [JsonPropertyName("website")]
    public string Website { get; set; } = string.Empty;

    [JsonPropertyName("country")]
    public string Country { get; set; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("leadId")]
    public string LeadId { get; set; } = string.Empty;
}

public sealed class QualifyLeadsRequest
{
    [JsonPropertyName("leadIds")]
    public List<string> LeadIds { get; set; } = new();

    [JsonPropertyName("onlyUnscoredOrLowConfidence")]
    public bool OnlyUnscoredOrLowConfidence { get; set; }
}

public sealed class FindDecisionMakersRequest
{
    [JsonPropertyName("leadId")]
    public string LeadId { get; set; } = string.Empty;

    [JsonPropertyName("companyName")]
    public string CompanyName { get; set; } = string.Empty;

    [JsonPropertyName("website")]
    public string Website { get; set; } = string.Empty;
}

public sealed class FindOutsourcingOpportunitiesRequest
{
    [JsonPropertyName("country")]
    public string Country { get; set; } = "United States";

    [JsonPropertyName("states")]
    public List<string> States { get; set; } = new();

    [JsonPropertyName("focusSignal")]
    public string FocusSignal { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; } = 0; // 0 = auto-discover all available leads in selected state/region
}

public sealed class WeeklyReportRequest
{
    [JsonPropertyName("daysBack")]
    public int DaysBack { get; set; } = 7;

    [JsonPropertyName("saveToFile")]
    public bool SaveToFile { get; set; } = true;
}

public sealed class CommandExecutionResult
{
    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("leads")]
    public List<LeadRecord> Leads { get; set; } = new();

    [JsonPropertyName("skippedDuplicates")]
    public List<string> SkippedDuplicates { get; set; } = new();

    [JsonPropertyName("excludedReasons")]
    public List<string> ExcludedReasons { get; set; } = new();

    [JsonPropertyName("trace")]
    public List<string> Trace { get; set; } = new();

    [JsonPropertyName("reportMarkdown")]
    public string ReportMarkdown { get; set; } = string.Empty;

    [JsonPropertyName("reportPath")]
    public string ReportPath { get; set; } = string.Empty;
}
