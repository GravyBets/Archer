'use strict';

/* Archer spend guard — local preflight limits, not an OpenAI billing control. */
(() => {
  const el = id => document.getElementById(id);
  let initialized = false;
  let saving = false;
  let fundingMonth = null;
  const money = n => '$' + Number(n || 0).toFixed(4);

  function render(data) {
    el('spendCounted').textContent = money(data.budgetCountedUsd);
    el('spendRemaining').textContent = money(data.remainingEstimatedUsd);
    el('spendUncertain').textContent =
      money(Number(data.uncertainReservedUsd || 0) + Number(data.inFlightReservedUsd || 0));
    el('spendPauseIndicator').textContent = data.settings.paused ? 'PAUSED' : 'ACTIVE';
    el('spendPauseIndicator').classList.toggle('spend-paused', data.settings.paused);
    const known = Number(data.knownEstimatedUsd || 0);
    el('spendStatus').textContent = data.settings.paused
      ? 'Paid Archer AI requests are currently paused.'
      : 'Known usage: ' + money(known) + '. In-flight and uncertain costs count toward your budget.';
    const f = data.funding;
    if (f) {
      el('fundingStatus').textContent = f.status + ' · effective AI ceiling ' + money(f.effectiveCapUsd) + ' · AI remaining ' + money(f.availableUsd);
      el('overallCostStatus').textContent = f.overallCostCeilingUsd == null
        ? 'No current confirmed overall cost ceiling. Enter a ceiling and report non-AI commitments to track combined exposure.'
        : 'Overall: '+money(f.overallCommittedUsd)+' committed of '+money(f.overallCostCeilingUsd)+' · '+money(f.overallRemainingUsd)+' remaining. Based on your reported non-AI costs and counted/reserved AI estimates.';
      el('spendPauseIndicator').textContent = f.availableUsd > 0 ? 'FUNDED' : 'BLOCKED';
      el('spendPauseIndicator').classList.toggle('spend-paused', f.availableUsd <= 0);
      if (fundingMonth !== f.month) {
        fundingMonth = f.month;
        el('fundingMonth').value = f.month;
        el('fundingRevenue').value = f.plan?.collectedRevenueUsd ?? 0;
        el('fundingCosts').value = f.plan?.otherObligationsUsd ?? 0;
        el('fundingStartup').value = f.plan?.startupAllowanceUsd ?? 0;
        el('fundingReserve').value = f.plan?.retainedReserveUsd ?? 0;
        el('fundingOverallCeiling').value = f.plan?.overallCostCeilingUsd ?? '';
        el('fundingConfirm').checked = false;
      }
    }
    if (!initialized) {
      el('spendMonthly').value = data.settings.monthlyBudgetUsd;
      el('spendPerRequest').value = data.settings.perRequestCapUsd;
      el('spendPaused').checked = !!data.settings.paused;
      initialized = true;
    }
  }

  async function refresh() {
    if (saving) return;
    try { render(await api('/api/spending')); }
    catch (error) { el('spendStatus').textContent = 'Could not load budget: ' + error.message; }
  }

  el('spendSettingsForm').addEventListener('submit', async event => {
    event.preventDefault();
    if (saving || appState.busy) return;
    saving = true;
    el('spendSaveButton').disabled = true;
    try {
      const settings = {
        monthlyBudgetUsd: Number(el('spendMonthly').value),
        perRequestCapUsd: Number(el('spendPerRequest').value),
        paused: el('spendPaused').checked
      };
      const result = await api('/api/spending/settings', {
        method: 'POST', body: JSON.stringify(settings)
      });
      notice(result.message);
      render(await api('/api/spending'));
    } catch (error) {
      notice('Spending settings could not be saved: ' + error.message, true);
    } finally {
      saving = false;
      el('spendSaveButton').disabled = false;
    }
  });

  el('fundingForm').addEventListener('submit', async event => {
    event.preventDefault();
    if (saving || !el('fundingConfirm').checked) return;
    saving = true;
    el('fundingSave').disabled = true;
    try {
      const body = { month: el('fundingMonth').value,
        collectedRevenueUsd: el('fundingRevenue').valueAsNumber,
        otherObligationsUsd: el('fundingCosts').valueAsNumber,
        startupAllowanceUsd: el('fundingStartup').valueAsNumber,
        retainedReserveUsd: el('fundingReserve').valueAsNumber,
        overallCostCeilingUsd: el('fundingOverallCeiling').value === '' ? null : el('fundingOverallCeiling').valueAsNumber,
        confirm: true };
      await api('/api/spending/funding', { method: 'POST', body: JSON.stringify(body) });
      el('fundingConfirm').checked = false;
      notice('Funding confirmed for this UTC month only.');
      render(await api('/api/spending'));
    } catch (error) { notice('Funding not saved: ' + error.message, true); }
    finally { saving = false; el('fundingSave').disabled = false; }
  });
  window.SpendingDashboard = { refresh };
  refresh();
})();
