using System.Text.Json;
using RapLeadAgent.Models;

namespace RapLeadAgent.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _baseDir;
    private readonly string _configPath;
    private readonly string _envPath;
    private readonly object _lock = new();
    private AgentSettings _settings;

    public ConfigService(string baseDir, string? dataRootDir = null)
    {
        _baseDir = baseDir;
        var root = string.IsNullOrWhiteSpace(dataRootDir) ? baseDir : dataRootDir;
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(dataDir);
        _configPath = Path.Combine(dataDir, "settings.json");
        _envPath = Path.Combine(baseDir, ".env");
        _settings = LoadSettingsInternal();
    }

    public string BaseDirectory => _baseDir;

    public AgentSettings GetSettings()
    {
        lock (_lock)
        {
            return new AgentSettings
            {
                GeminiApiKey = ResolveApiKey(_settings.GeminiApiKey),
                GeminiModel = ResolveModel(_settings.GeminiModel),
                SearchMode = NormalizeSearchMode(
                    !string.IsNullOrWhiteSpace(_settings.SearchMode)
                        ? _settings.SearchMode
                        : Environment.GetEnvironmentVariable("RAP_SEARCH_MODE")),
                RapProfile = new RapCompanyProfile
                {
                    CompanyName = _settings.RapProfile.CompanyName,
                    Location = _settings.RapProfile.Location,
                    BusinessType = _settings.RapProfile.BusinessType,
                    PrimaryTargetService = _settings.RapProfile.PrimaryTargetService,
                    TargetMarket = _settings.RapProfile.TargetMarket,
                    VerifiedSoftwareExpertise = _settings.RapProfile.VerifiedSoftwareExpertise,
                    VerifiedCertifications = _settings.RapProfile.VerifiedCertifications,
                    VerifiedNotes = _settings.RapProfile.VerifiedNotes
                }
            };
        }
    }

    public AgentSettingsView GetPublicView()
    {
        var current = GetSettings();
        return new AgentSettingsView
        {
            HasApiKey = !string.IsNullOrWhiteSpace(current.GeminiApiKey),
            MaskedApiKey = MaskKey(current.GeminiApiKey),
            GeminiModel = current.GeminiModel,
            SearchMode = current.SearchMode,
            RapProfile = current.RapProfile
        };
    }

    public AgentSettingsView UpdateSettings(
        string? apiKey,
        string? model,
        RapCompanyProfile? rapProfile,
        string? searchMode = null)
    {
        lock (_lock)
        {
            if (apiKey is not null)
            {
                var trimmed = apiKey.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !trimmed.Contains("****", StringComparison.Ordinal))
                {
                    _settings.GeminiApiKey = trimmed;
                    WriteEnvFile(trimmed, string.IsNullOrWhiteSpace(model) ? _settings.GeminiModel : model.Trim());
                }
            }

            if (!string.IsNullOrWhiteSpace(model))
            {
                _settings.GeminiModel = model.Trim();
                if (!string.IsNullOrWhiteSpace(_settings.GeminiApiKey))
                {
                    WriteEnvFile(_settings.GeminiApiKey, _settings.GeminiModel);
                }
            }

            if (!string.IsNullOrWhiteSpace(searchMode))
            {
                _settings.SearchMode = NormalizeSearchMode(searchMode);
            }

            if (rapProfile is not null)
            {
                _settings.RapProfile = new RapCompanyProfile
                {
                    CompanyName = string.IsNullOrWhiteSpace(rapProfile.CompanyName) ? "RAP Technologies" : rapProfile.CompanyName.Trim(),
                    Location = string.IsNullOrWhiteSpace(rapProfile.Location) ? "Pondicherry, India" : rapProfile.Location.Trim(),
                    BusinessType = string.IsNullOrWhiteSpace(rapProfile.BusinessType) ? "Engineering and technology services" : rapProfile.BusinessType.Trim(),
                    PrimaryTargetService = string.IsNullOrWhiteSpace(rapProfile.PrimaryTargetService) ? "Structural Detailing" : rapProfile.PrimaryTargetService.Trim(),
                    TargetMarket = string.IsNullOrWhiteSpace(rapProfile.TargetMarket) ? "United States" : rapProfile.TargetMarket.Trim(),
                    VerifiedSoftwareExpertise = rapProfile.VerifiedSoftwareExpertise?.Trim() ?? string.Empty,
                    VerifiedCertifications = rapProfile.VerifiedCertifications?.Trim() ?? string.Empty,
                    VerifiedNotes = rapProfile.VerifiedNotes?.Trim() ?? string.Empty
                };
            }

            SaveSettingsInternal(_settings);
            return GetPublicView();
        }
    }

    private AgentSettings LoadSettingsInternal()
    {
        AgentSettings settings = new();
        if (File.Exists(_configPath))
        {
            try
            {
                var json = File.ReadAllText(_configPath);
                settings = JsonSerializer.Deserialize<AgentSettings>(json, JsonOptions) ?? new AgentSettings();
            }
            catch
            {
                settings = new AgentSettings();
            }
        }

        // Load from .env if present
        if (File.Exists(_envPath))
        {
            foreach (var rawLine in File.ReadAllLines(_envPath))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                {
                    continue;
                }

                var idx = line.IndexOf('=');
                if (idx <= 0) continue;

                var key = line[..idx].Trim();
                var val = line[(idx + 1)..].Trim().Trim('"').Trim('\'');

                if (key.Equals("GEMINI_API_KEY", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(settings.GeminiApiKey) &&
                    !string.IsNullOrWhiteSpace(val))
                {
                    settings.GeminiApiKey = val;
                }
                else if (key.Equals("GEMINI_MODEL", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(val))
                {
                    settings.GeminiModel = val;
                }
            }
        }

        // Apply environment defaults when settings.json hasn't been created yet
        if (!File.Exists(_configPath))
        {
            var envModel = Environment.GetEnvironmentVariable("GEMINI_MODEL");
            if (!string.IsNullOrWhiteSpace(envModel))
            {
                settings.GeminiModel = envModel.Trim();
            }

            var envSearchMode = Environment.GetEnvironmentVariable("RAP_SEARCH_MODE");
            if (!string.IsNullOrWhiteSpace(envSearchMode))
            {
                settings.SearchMode = NormalizeSearchMode(envSearchMode);
            }
        }

        return settings;
    }

    private string ResolveApiKey(string storedKey)
    {
        if (!string.IsNullOrWhiteSpace(storedKey))
        {
            return storedKey.Trim();
        }

        var envVar = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return string.IsNullOrWhiteSpace(envVar) ? string.Empty : envVar.Trim();
    }

    private string ResolveModel(string storedModel)
    {
        if (!string.IsNullOrWhiteSpace(storedModel))
        {
            return storedModel.Trim();
        }

        var envModel = Environment.GetEnvironmentVariable("GEMINI_MODEL");
        return string.IsNullOrWhiteSpace(envModel) ? "gemini-3.5-flash-lite" : envModel.Trim();
    }

    private void SaveSettingsInternal(AgentSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_configPath, json);
    }

    private void WriteEnvFile(string apiKey, string model)
    {
        try
        {
            var lines = new[]
            {
                "# RAP Technologies AI Lead Research Agent Configuration",
                $"GEMINI_API_KEY={apiKey}",
                $"GEMINI_MODEL={model}"
            };
            File.WriteAllLines(_envPath, lines);
        }
        catch
        {
            // Ignore if application directory is read-only in a containerized cloud environment
        }
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (key.Length <= 8) return new string('*', key.Length);
        return $"{key[..4]}****{key[^4..]}";
    }

    private static string NormalizeSearchMode(string? mode) => mode?.Trim() switch
    {
        "FreeTierWebSearch" => "FreeTierWebSearch",
        "GeminiGoogleSearch" => "GeminiGoogleSearch",
        _ => "Auto"
    };
}
