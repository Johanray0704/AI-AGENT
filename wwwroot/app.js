const state = {
  leads: [],
  settings: null
};

const els = {
  apiStatusPill: document.getElementById("apiStatusPill"),
  kpiTotal: document.getElementById("kpiTotal"),
  kpiHigh: document.getElementById("kpiHigh"),
  kpiGood: document.getElementById("kpiGood"),
  kpiDecisionMakers: document.getElementById("kpiDecisionMakers"),
  leadsTableBody: document.getElementById("leadsTableBody"),
  commandOutput: document.getElementById("commandOutput"),
  commandOutputTitle: document.getElementById("commandOutputTitle"),
  commandSummary: document.getElementById("commandSummary"),
  commandTrace: document.getElementById("commandTrace"),
  commandMarkdownBox: document.getElementById("commandMarkdownBox"),
  leadModal: document.getElementById("leadModal"),
  detailLeadId: document.getElementById("detailLeadId"),
  detailCompanyName: document.getElementById("detailCompanyName"),
  leadDetailBody: document.getElementById("leadDetailBody"),
  settingsModal: document.getElementById("settingsModal"),
  settingsFeedback: document.getElementById("settingsFeedback")
};

async function apiJson(url, options = {}) {
  const { timeoutMs = 180000, ...fetchOptions } = options;
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const resp = await fetch(url, {
      headers: { "Content-Type": "application/json" },
      signal: controller.signal,
      ...fetchOptions
    });
    const data = await resp.json().catch(() => ({}));
    if (resp.status === 401 && !url.startsWith("/api/auth/")) {
      showAuthModal();
      throw new Error(data.error || "Authentication required.");
    }
    if (!resp.ok) {
      throw new Error(data.error || data.message || `Request failed (${resp.status})`);
    }
    return data;
  } catch (err) {
    if (err.name === "AbortError") {
      throw new Error(`Request timed out after ${Math.round(timeoutMs / 1000)}s.`);
    }
    throw err;
  } finally {
    clearTimeout(timer);
  }
}

function escapeHtml(str) {
  return String(str ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function priorityPill(priority) {
  const p = (priority || "").toLowerCase();
  if (p.includes("high")) return `<span class="pill pill-ok">${escapeHtml(priority)}</span>`;
  if (p.includes("good")) return `<span class="pill pill-info">${escapeHtml(priority)}</span>`;
  if (p.includes("moderate")) return `<span class="pill pill-warn">${escapeHtml(priority)}</span>`;
  return `<span class="pill pill-low">${escapeHtml(priority)}</span>`;
}

function confidencePill(conf) {
  const c = (conf || "LOW").toUpperCase();
  if (c === "HIGH") return `<span class="pill pill-ok">HIGH</span>`;
  if (c === "MEDIUM") return `<span class="pill pill-info">MEDIUM</span>`;
  return `<span class="pill pill-warn">LOW</span>`;
}

async function loadSettings() {
  const s = await apiJson("/api/settings");
  state.settings = s;
  if (s.hasApiKey) {
    els.apiStatusPill.textContent = `Gemini Ready (${s.geminiModel})`;
    els.apiStatusPill.className = "pill pill-ok";
  } else {
    els.apiStatusPill.textContent = "API Key Not Set";
    els.apiStatusPill.className = "pill pill-warn";
  }

  document.getElementById("settingsApiKey").value = s.maskedApiKey || "";
  const activeModel = s.geminiModel || "gemini-3.5-flash-lite";
  document.getElementById("settingsModel").value = activeModel;
  syncModelSelectFromInput(activeModel);
  document.getElementById("settingsSearchMode").value = s.searchMode || "Auto";
  document.getElementById("rapSoftware").value = s.rapProfile?.verifiedSoftwareExpertise || "";
  document.getElementById("rapCerts").value = s.rapProfile?.verifiedCertifications || "";
  document.getElementById("rapNotes").value = s.rapProfile?.verifiedNotes || "";
}

function syncModelSelectFromInput(modelId) {
  const selectEl = document.getElementById("settingsModelSelect");
  const match = Array.from(selectEl.options).find(opt => opt.value === modelId);
  selectEl.value = match ? modelId : "__custom__";
}

async function loadLeads() {
  const params = new URLSearchParams();
  const search = document.getElementById("filterSearch").value.trim();
  const country = document.getElementById("filterCountry").value.trim();
  const priority = document.getElementById("filterPriority").value;
  const confidence = document.getElementById("filterConfidence").value;
  if (search) params.set("search", search);
  if (country && country.toLowerCase() !== "all" && country.toLowerCase() !== "all countries") {
    params.set("country", country);
  }
  if (priority && priority !== "All") params.set("priority", priority);
  if (confidence && confidence !== "All") params.set("confidence", confidence);

  const leads = await apiJson(`/api/leads?${params.toString()}`);
  state.leads = leads;
  renderKpis(leads);
  renderTable(leads);
}

function renderKpis(leads) {
  els.kpiTotal.textContent = leads.length;
  els.kpiHigh.textContent = leads.filter(l => l.leadScore >= 80).length;
  els.kpiGood.textContent = leads.filter(l => l.leadScore >= 60 && l.leadScore <= 79).length;
  els.kpiDecisionMakers.textContent = leads.filter(l =>
    l.decisionMakerName && l.decisionMakerName !== "Not Found").length;
}

function renderTable(leads) {
  if (!leads.length) {
    els.leadsTableBody.innerHTML =
      `<tr><td colspan="10" class="empty-cell">No matching leads found. Select any country and run Command 1 or Command 2 to add verified prospects.</td></tr>`;
    return;
  }

  els.leadsTableBody.innerHTML = leads.map(l => `
    <tr>
      <td><span class="badge">${escapeHtml(l.leadId)}</span></td>
      <td>
        <strong>${escapeHtml(l.companyName)}</strong><br/>
        <span class="muted small">${
          l.officialWebsite && l.officialWebsite !== "Not Found"
            ? `<a href="${escapeHtml(l.officialWebsite)}" target="_blank" rel="noopener">${escapeHtml(l.officialWebsite)}</a>`
            : "Website: Not Found"
        }</span>
      </td>
      <td>${escapeHtml(l.headquarters)}<br/><span class="muted small">${escapeHtml(l.state)} &bull; ${escapeHtml(l.country)}</span></td>
      <td>${escapeHtml(l.companyCategory)}</td>
      <td>
        ${escapeHtml(l.decisionMakerName)}<br/>
        <span class="muted small">${escapeHtml(l.decisionMakerDesignation)}</span>
      </td>
      <td><strong>${l.leadScore}</strong> / 100</td>
      <td>${priorityPill(l.leadPriority)}</td>
      <td>${confidencePill(l.researchConfidence)}</td>
      <td>${escapeHtml(l.dateResearched)}</td>
      <td>
        <button class="btn btn-secondary small" onclick="openLeadDetail('${escapeHtml(l.leadId)}')">Inspect</button>
      </td>
    </tr>
  `).join("");
}

window.openLeadDetail = async function (leadId) {
  const l = await apiJson(`/api/leads/${encodeURIComponent(leadId)}`);
  els.detailLeadId.textContent = l.leadId;
  els.detailCompanyName.textContent = l.companyName;

  const sb = l.scoreBreakdown || {};
  const sourcesHtml = (l.sourceUrls || []).length
    ? `<ul>${l.sourceUrls.map(u => `<li><a href="${escapeHtml(u)}" target="_blank" rel="noopener">${escapeHtml(u)}</a></li>`).join("")}</ul>`
    : `<p class="muted">Not Found</p>`;

  const verifiedFactsHtml = (l.verifiedFacts || []).length
    ? `<ul>${l.verifiedFacts.map(f => `<li>${escapeHtml(f)}</li>`).join("")}</ul>`
    : `<p class="muted">None recorded.</p>`;

  const assessmentsHtml = (l.opportunityAssessments || []).length
    ? `<ul>${l.opportunityAssessments.map(a => `<li>${escapeHtml(a)}</li>`).join("")}</ul>`
    : `<p class="muted">None recorded.</p>`;

  const flagsHtml = (l.qualityFlags || []).length
    ? `<div class="feedback err"><strong>Quality Flags:</strong><ul>${l.qualityFlags.map(f => `<li>${escapeHtml(f)}</li>`).join("")}</ul></div>`
    : "";

  els.leadDetailBody.innerHTML = `
    <div class="detail-grid">
      <div class="detail-box">
        <h4>Company Profile</h4>
        <p><strong>Website:</strong> ${escapeHtml(l.officialWebsite)}</p>
        <p><strong>Headquarters:</strong> ${escapeHtml(l.headquarters)} (${escapeHtml(l.state)}, ${escapeHtml(l.country)})</p>
        <p><strong>Category:</strong> ${escapeHtml(l.companyCategory)}</p>
        <p><strong>Company Size:</strong> ${escapeHtml(l.companySize)}</p>
        <p><strong>Detailing Model:</strong> ${escapeHtml(l.detailingInHouseOrExternal)}</p>
        <p><strong>Date Researched:</strong> ${escapeHtml(l.dateResearched)}</p>
      </div>
      <div class="detail-box">
        <h4>Decision Maker &amp; Public Contact</h4>
        <p><strong>Name:</strong> ${escapeHtml(l.decisionMakerName)}</p>
        <p><strong>Designation:</strong> ${escapeHtml(l.decisionMakerDesignation)}</p>
        <p><strong>LinkedIn:</strong> ${
          l.linkedInProfile && l.linkedInProfile !== "Not Found"
            ? `<a href="${escapeHtml(l.linkedInProfile)}" target="_blank" rel="noopener">${escapeHtml(l.linkedInProfile)}</a>`
            : "Not Found"
        }</p>
        <p><strong>Public Email:</strong> ${escapeHtml(l.publicBusinessEmail)}</p>
        <p><strong>Public Phone:</strong> ${escapeHtml(l.publicBusinessPhoneNumber)}</p>
      </div>
    </div>

    <div class="detail-box" style="margin-bottom:0.85rem;">
      <h4>Score Breakdown — ${l.leadScore}/100 (${escapeHtml(l.leadPriority)} &bull; Confidence: ${escapeHtml(l.researchConfidence)})</h4>
      <div class="score-bars">
        <div>Relevance to Structural Detailing: <strong>${sb.relevanceToStructuralDetailing ?? 0}/25</strong></div>
        <div>Structural Steel Project Involvement: <strong>${sb.structuralSteelProjectInvolvement ?? 0}/20</strong></div>
        <div>Potential Outsourcing Opportunity: <strong>${sb.potentialOutsourcingOpportunity ?? 0}/20</strong></div>
        <div>Company Size &amp; Project Activity: <strong>${sb.companySizeAndProjectActivity ?? 0}/15</strong></div>
        <div>Identifiable Decision-Maker: <strong>${sb.identifiableRelevantDecisionMaker ?? 0}/10</strong></div>
        <div>Recent Business Activity: <strong>${sb.recentBusinessActivity ?? 0}/10</strong></div>
      </div>
      <p class="muted" style="margin-top:0.5rem;">${escapeHtml(sb.scoringNotes || "")}</p>
    </div>

    <div class="detail-grid">
      <div class="detail-box">
        <h4>Engineering &amp; Steel Scope</h4>
        <p><strong>Description:</strong> ${escapeHtml(l.companyDescription)}</p>
        <p><strong>Structural Services:</strong> ${escapeHtml(l.structuralServices)}</p>
        <p><strong>Main Engineering Services:</strong> ${escapeHtml(l.mainEngineeringServices)}</p>
        <p><strong>Project Types:</strong> ${escapeHtml(l.projectTypes)}</p>
        <p><strong>Industries Served:</strong> ${escapeHtml(l.industriesServed)}</p>
      </div>
      <div class="detail-box">
        <h4>Detailing Opportunity &amp; Evidence</h4>
        <p><strong>Potential Opportunity:</strong> ${escapeHtml(l.potentialDetailingOpportunity)}</p>
        <p><strong>Supporting Evidence:</strong> ${escapeHtml(l.evidenceSupportingOpportunity)}</p>
      </div>
    </div>

    <div class="detail-grid">
      <div class="detail-box">
        <h4>Verified Facts</h4>
        ${verifiedFactsHtml}
      </div>
      <div class="detail-box">
        <h4>Agent Opportunity Assessments</h4>
        ${assessmentsHtml}
      </div>
    </div>

    <div class="detail-box">
      <h4>Source URLs</h4>
      ${sourcesHtml}
    </div>

    ${flagsHtml}

    <div class="panel-actions">
      <button class="btn btn-secondary" onclick="runLeadAction('deep', '${escapeHtml(l.leadId)}')">Re-Run Deep Research</button>
      <button class="btn btn-secondary" onclick="runLeadAction('dm', '${escapeHtml(l.leadId)}')">Find Decision Makers</button>
      <button class="btn btn-danger" onclick="deleteLead('${escapeHtml(l.leadId)}')">Delete Lead</button>
    </div>
  `;

  els.leadModal.classList.remove("hidden");
};

window.deleteLead = async function (leadId) {
  if (!confirm(`Delete ${leadId} from the database?`)) return;
  await apiJson(`/api/leads/${encodeURIComponent(leadId)}`, { method: "DELETE" });
  els.leadModal.classList.add("hidden");
  await loadLeads();
};

window.runLeadAction = async function (action, leadId) {
  els.leadModal.classList.add("hidden");
  if (action === "deep") {
    await executeCommand("COMMAND 2: DEEP RESEARCH", "/api/commands/deep-research", { leadId });
  } else if (action === "dm") {
    await executeCommand("COMMAND 4: FIND DECISION MAKERS", "/api/commands/decision-makers", { leadId });
  }
};

function showOutput(title, summary, trace = [], markdown = "") {
  els.commandOutput.classList.remove("hidden");
  els.commandOutputTitle.textContent = title;
  els.commandSummary.textContent = summary;

  if (trace && trace.length) {
    els.commandTrace.textContent = trace.join("\n");
    els.commandTrace.classList.remove("hidden");
  } else {
    els.commandTrace.classList.add("hidden");
  }

  if (markdown) {
    els.commandMarkdownBox.textContent = markdown;
    els.commandMarkdownBox.classList.remove("hidden");
  } else {
    els.commandMarkdownBox.classList.add("hidden");
  }
}

let activeJobId = null;

async function executeCommand(title, url, body, buttonEl = null) {
  if (buttonEl) buttonEl.disabled = true;
  const cancelBtn = document.getElementById("cancelJobBtn");
  const jobUrl = url.replace("/api/commands/", "/api/jobs/");

  showOutput(title, "Starting background research job...", []);
  try {
    const startResp = await apiJson(jobUrl, {
      method: "POST",
      timeoutMs: 15000,
      body: JSON.stringify(body)
    });

    activeJobId = startResp.jobId;
    cancelBtn.classList.remove("hidden");
    cancelBtn.disabled = false;

    let lastSavedCount = 0;
    while (true) {
      await new Promise(r => setTimeout(r, 2000));
      const job = await apiJson(`/api/jobs/${encodeURIComponent(activeJobId)}`, { timeoutMs: 15000 });

      if (job.savedLeadCount > lastSavedCount) {
        lastSavedCount = job.savedLeadCount;
        await loadLeads();
      }

      if (job.status === "running") {
        showOutput(
          `${title} (Running • ${job.elapsedSeconds}s)`,
          `Verified & saved ${job.savedLeadCount} lead(s) so far...`,
          job.trace || []
        );
        continue;
      }

      cancelBtn.classList.add("hidden");
      activeJobId = null;

      if (job.status === "completed" && job.result) {
        const res = job.result;
        const trace = [...(res.trace || [])];
        if (res.skippedDuplicates?.length) {
          trace.push("Skipped duplicates: " + res.skippedDuplicates.join("; "));
        }
        if (res.excludedReasons?.length) {
          trace.push("Excluded: " + res.excludedReasons.join("; "));
        }
        if (res.reportPath) {
          trace.push("Saved file: " + res.reportPath);
        }
        showOutput(res.command || title, res.summary || "Completed.", trace, res.reportMarkdown || "");
        await loadLeads();
      } else if (job.status === "cancelled") {
        showOutput(`${title} — Cancelled`, job.error || `Stopped early. Saved ${job.savedLeadCount} lead(s).`, job.trace || []);
        await loadLeads();
      } else {
        showOutput(`${title} — Error`, job.error || "Job failed.", job.trace || []);
        await loadLeads();
      }
      break;
    }
  } catch (err) {
    cancelBtn.classList.add("hidden");
    activeJobId = null;
    showOutput(title + " — Error", err.message, []);
  } finally {
    if (buttonEl) buttonEl.disabled = false;
  }
}

document.getElementById("cancelJobBtn").addEventListener("click", async () => {
  if (!activeJobId) return;
  const btn = document.getElementById("cancelJobBtn");
  btn.disabled = true;
  try {
    await apiJson(`/api/jobs/${encodeURIComponent(activeJobId)}/cancel`, { method: "POST" });
  } catch {
    // Ignore cancel errors
  }
});

// Tab switching
document.getElementById("commandTabs").addEventListener("click", e => {
  const btn = e.target.closest(".tab");
  if (!btn) return;
  document.querySelectorAll(".tab").forEach(t => t.classList.remove("active"));
  document.querySelectorAll(".tab-panel").forEach(p => p.classList.remove("active"));
  btn.classList.add("active");
  document.getElementById(`panel-${btn.dataset.tab}`).classList.add("active");
});

// Command buttons
document.getElementById("runDiscoverBtn").addEventListener("click", e => {
  const statesRaw = document.getElementById("discoverStates").value;
  const states = statesRaw.split(",").map(s => s.trim()).filter(Boolean);
  executeCommand("COMMAND 1: DISCOVER LEADS", "/api/jobs/discover", {
    country: document.getElementById("discoverCountry").value.trim() || "United States",
    states,
    icpCategory: document.getElementById("discoverIcp").value,
    focusQuery: document.getElementById("discoverFocus").value.trim(),
    count: 0
  }, e.target);
});

document.getElementById("runDeepBtn").addEventListener("click", e => {
  executeCommand("COMMAND 2: DEEP RESEARCH", "/api/commands/deep-research", {
    companyName: document.getElementById("deepCompany").value.trim(),
    website: document.getElementById("deepWebsite").value.trim(),
    country: document.getElementById("deepCountry").value.trim(),
    state: document.getElementById("deepState").value.trim(),
    leadId: document.getElementById("deepLeadId").value.trim()
  }, e.target);
});

document.getElementById("runQualifyBtn").addEventListener("click", e => {
  const ids = document.getElementById("qualifyIds").value.split(",").map(s => s.trim()).filter(Boolean);
  executeCommand("COMMAND 3: QUALIFY LEADS", "/api/commands/qualify", {
    leadIds: ids,
    onlyUnscoredOrLowConfidence: document.getElementById("qualifyOnlyLow").checked
  }, e.target);
});

document.getElementById("runDmBtn").addEventListener("click", e => {
  executeCommand("COMMAND 4: FIND DECISION MAKERS", "/api/commands/decision-makers", {
    leadId: document.getElementById("dmLeadId").value.trim(),
    companyName: document.getElementById("dmCompany").value.trim(),
    website: document.getElementById("dmWebsite").value.trim()
  }, e.target);
});

document.getElementById("runOutBtn").addEventListener("click", e => {
  const states = document.getElementById("outStates").value.split(",").map(s => s.trim()).filter(Boolean);
  executeCommand("COMMAND 5: FIND OUTSOURCING OPPORTUNITIES", "/api/commands/outsourcing", {
    country: document.getElementById("outCountry").value.trim() || "United States",
    states,
    focusSignal: document.getElementById("outSignal").value.trim(),
    count: Number(document.getElementById("outCount").value) || 3
  }, e.target);
});

document.getElementById("downloadCsvBtn").addEventListener("click", () => {
  const p = encodeURIComponent(document.getElementById("exportPriority").value);
  const c = encodeURIComponent(document.getElementById("exportCountry").value.trim() || "All");
  const s = encodeURIComponent(document.getElementById("exportState").value.trim() || "All");
  window.location.href = `/api/commands/export?minPriority=${p}&country=${c}&state=${s}&format=csv`;
});

document.getElementById("previewExportBtn").addEventListener("click", async () => {
  const p = encodeURIComponent(document.getElementById("exportPriority").value);
  const c = encodeURIComponent(document.getElementById("exportCountry").value.trim() || "All");
  const s = encodeURIComponent(document.getElementById("exportState").value.trim() || "All");
  const res = await apiJson(`/api/commands/export?minPriority=${p}&country=${c}&state=${s}`);
  showOutput(res.command, res.summary, res.reportPath ? [`Saved CSV: ${res.reportPath}`] : [], res.reportMarkdown);
});

document.getElementById("runReportBtn").addEventListener("click", e => {
  executeCommand("COMMAND 7: WEEKLY MARKET REPORT", "/api/commands/weekly-report", {
    daysBack: Number(document.getElementById("reportDays").value) || 7,
    saveToFile: true
  }, e.target);
});

// Filters & modals
document.getElementById("refreshLeadsBtn").addEventListener("click", loadLeads);
document.getElementById("filterSearch").addEventListener("input", loadLeads);
document.getElementById("filterCountry").addEventListener("input", loadLeads);
document.getElementById("filterPriority").addEventListener("change", loadLeads);
document.getElementById("filterConfidence").addEventListener("change", loadLeads);
document.getElementById("closeOutputBtn").addEventListener("click", () => els.commandOutput.classList.add("hidden"));
document.getElementById("closeLeadModalBtn").addEventListener("click", () => els.leadModal.classList.add("hidden"));

document.getElementById("openSettingsBtn").addEventListener("click", async () => {
  await loadSettings();
  els.settingsFeedback.classList.add("hidden");
  els.settingsModal.classList.remove("hidden");
});
document.getElementById("closeSettingsBtn").addEventListener("click", () => els.settingsModal.classList.add("hidden"));

document.getElementById("settingsModelSelect").addEventListener("change", e => {
  const val = e.target.value;
  const input = document.getElementById("settingsModel");
  if (val === "__custom__") {
    input.focus();
    input.select();
  } else {
    input.value = val;
  }
});

document.getElementById("settingsModel").addEventListener("input", e => {
  syncModelSelectFromInput(e.target.value.trim());
});

document.getElementById("fetchModelsBtn").addEventListener("click", async e => {
  const btn = e.currentTarget;
  btn.disabled = true;
  els.settingsFeedback.className = "feedback";
  els.settingsFeedback.textContent = "Fetching live models enabled for your Gemini API key...";
  els.settingsFeedback.classList.remove("hidden");
  try {
    const res = await apiJson("/api/settings/models", {
      method: "POST",
      timeoutMs: 20000,
      body: JSON.stringify({
        geminiApiKey: document.getElementById("settingsApiKey").value
      })
    });
    const models = res.models || [];
    const selectEl = document.getElementById("settingsModelSelect");
    const existingLiveGroup = document.getElementById("liveModelsGroup");
    if (existingLiveGroup) existingLiveGroup.remove();

    const group = document.createElement("optgroup");
    group.id = "liveModelsGroup";
    group.label = `Live Models From Your API Key (${models.length})`;
    for (const m of models) {
      const opt = document.createElement("option");
      opt.value = m.id;
      opt.textContent = `${m.displayName} (${m.id})`;
      group.appendChild(opt);
    }
    selectEl.insertBefore(group, selectEl.firstChild);
    syncModelSelectFromInput(document.getElementById("settingsModel").value.trim());

    els.settingsFeedback.className = "feedback ok";
    els.settingsFeedback.textContent = `Loaded ${models.length} live Gemini model(s) from your API key.`;
  } catch (err) {
    els.settingsFeedback.className = "feedback err";
    els.settingsFeedback.textContent = err.message;
  } finally {
    btn.disabled = false;
  }
});

document.getElementById("testKeyBtn").addEventListener("click", async e => {
  const btn = e.currentTarget;
  btn.disabled = true;
  els.settingsFeedback.className = "feedback";
  els.settingsFeedback.textContent = "Testing Gemini API connection (up to 20s)...";
  els.settingsFeedback.classList.remove("hidden");
  try {
    const res = await apiJson("/api/settings/test", {
      method: "POST",
      timeoutMs: 25000,
      body: JSON.stringify({
        geminiApiKey: document.getElementById("settingsApiKey").value,
        geminiModel: document.getElementById("settingsModel").value
      })
    });
    els.settingsFeedback.className = "feedback ok";
    els.settingsFeedback.textContent = res.message;
  } catch (err) {
    els.settingsFeedback.className = "feedback err";
    els.settingsFeedback.textContent = err.message;
  } finally {
    btn.disabled = false;
  }
});

document.getElementById("saveSettingsBtn").addEventListener("click", async () => {
  try {
    await apiJson("/api/settings", {
      method: "POST",
      body: JSON.stringify({
        geminiApiKey: document.getElementById("settingsApiKey").value,
        geminiModel: document.getElementById("settingsModel").value,
        searchMode: document.getElementById("settingsSearchMode").value,
        rapProfile: {
          companyName: "RAP Technologies",
          location: "Pondicherry, India",
          businessType: "Engineering and technology services",
          primaryTargetService: "Structural Detailing",
          targetMarket: "United States",
          verifiedSoftwareExpertise: document.getElementById("rapSoftware").value.trim(),
          verifiedCertifications: document.getElementById("rapCerts").value.trim(),
          verifiedNotes: document.getElementById("rapNotes").value.trim()
        }
      })
    });
    await loadSettings();
    els.settingsFeedback.className = "feedback ok";
    els.settingsFeedback.textContent = "Settings saved locally.";
    els.settingsFeedback.classList.remove("hidden");
  } catch (err) {
    els.settingsFeedback.className = "feedback err";
    els.settingsFeedback.textContent = err.message;
  }
});

function showAuthModal() {
  document.getElementById("loginPassword").value = "";
  document.getElementById("loginFeedback").classList.add("hidden");
  document.getElementById("authModal").classList.remove("hidden");
  setTimeout(() => document.getElementById("loginPassword").focus(), 50);
}

async function handleLogin() {
  const pw = document.getElementById("loginPassword").value;
  const fb = document.getElementById("loginFeedback");
  const btn = document.getElementById("loginBtn");
  btn.disabled = true;
  fb.classList.add("hidden");
  try {
    await apiJson("/api/auth/login", {
      method: "POST",
      timeoutMs: 10000,
      body: JSON.stringify({ password: pw })
    });
    document.getElementById("authModal").classList.add("hidden");
    document.getElementById("logoutBtn").classList.remove("hidden");
    await loadSettings();
    await loadLeads();
  } catch (err) {
    fb.className = "feedback err";
    fb.textContent = err.message;
    fb.classList.remove("hidden");
  } finally {
    btn.disabled = false;
  }
}

document.getElementById("loginBtn").addEventListener("click", handleLogin);
document.getElementById("loginPassword").addEventListener("keydown", e => {
  if (e.key === "Enter") handleLogin();
});

document.getElementById("logoutBtn").addEventListener("click", async () => {
  await apiJson("/api/auth/logout", { method: "POST", timeoutMs: 10000 });
  showAuthModal();
});

async function initApp() {
  try {
    const auth = await apiJson("/api/auth/status", { timeoutMs: 10000 });
    if (auth.authRequired) {
      document.getElementById("logoutBtn").classList.remove("hidden");
    }
    if (auth.authRequired && !auth.authenticated) {
      showAuthModal();
      return;
    }
  } catch {
    // Proceed cleanly if running locally
  }
  await loadSettings();
  await loadLeads();
}

// Init
initApp();
