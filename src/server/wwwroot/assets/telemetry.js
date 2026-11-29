(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const number = n => Number.isFinite(n) ? n.toLocaleString(undefined, { maximumFractionDigits: 1 }) : "—";
    const ms = n => Number.isFinite(n) ? number(n) + " ms" : "—";
    const memory = n => Number.isFinite(n) ? number(n / 1073741824) + " GiB" : "—";
    const percent = n => Number.isFinite(n) ? number(n) + "%" : "—";
    let busy = false;

    async function get(path) {
        const response = await fetch(apiServiceUrl + "/v1/server/telemetry" + path,
            { cache: "no-store", signal: AbortSignal.timeout(10000) });
        if (!response.ok) throw new Error("HTTP " + response.status);
        return response.json();
    }

    function visible() {
        return !document.hidden && byId("performance-panel").classList.contains("active");
    }

    function renderStatistics(data) {
        const tbody = byId("performance-series");
        tbody.replaceChildren();
        const entries = Object.entries(data.series || {}).sort(([a], [b]) => a.localeCompare(b));
        const select = byId("performance-model");
        const previous = select.value;
        select.replaceChildren();
        for (const [key, stats] of entries) {
            const row = document.createElement("tr");
            for (const value of [key, number(stats.requests), number(stats.failures), ms(stats.meanMs),
                ms(stats.p95UpperBoundMs), ms(stats.maxMs)]) {
                const cell = document.createElement("td");
                cell.textContent = value;
                row.append(cell);
            }
            tbody.append(row);
            const option = document.createElement("option");
            option.value = key;
            option.textContent = key;
            select.append(option);
        }
        if (entries.some(([key]) => key === previous)) select.value = previous;
        byId("performance-empty").hidden = entries.length !== 0;
    }

    function renderResources(data) {
        const points = data.points || [];
        const last = points[points.length - 1] || {};
        byId("performance-cpu").textContent = percent(last.cgroupCpuPercent);
        byId("performance-memory").textContent = memory(last.cgroupMemoryBytes);
        byId("performance-process").textContent = memory(last.workingSetBytes);
        byId("performance-process-cpu").textContent = percent(last.cpuPercent);
        byId("performance-quota").textContent = Number.isFinite(last.cgroupCpuQuotaCores)
            ? percent(last.cgroupCpuPercent == null ? null : last.cgroupCpuPercent / last.cgroupCpuQuotaCores)
                + " of " + number(last.cgroupCpuQuotaCores) + "-core quota" : "Quota unavailable";
        byId("performance-limit").textContent = Number.isFinite(last.cgroupMemoryLimitBytes)
            ? "Limit: " + memory(last.cgroupMemoryLimitBytes) : "Limit unavailable";
        byId("performance-uptime").textContent = Number.isFinite(data.uptimeSeconds)
            ? Math.floor(data.uptimeSeconds / 86400) + "d " + Math.floor(data.uptimeSeconds / 3600 % 24)
                + "h " + Math.floor(data.uptimeSeconds / 60 % 60) + "m" : "—";
    }

    async function refresh() {
        if (busy || !visible()) return;
        busy = true;
        const status = byId("performance-status");
        try {
            const minutes = byId("performance-window").value;
            const [summary, resources] = await Promise.all([get(""), get("/resources?minutes=" + minutes)]);
            renderStatistics(summary);
            renderResources(resources);
            const key = byId("performance-model").value;
            const history = key ? await get("/history?series=" + encodeURIComponent(key) + "&minutes=" + minutes) : { points: [] };
            renderHistory(history.points || []);
            status.textContent = "Updated " + new Date().toLocaleTimeString();
        } catch (error) {
            status.textContent = "Telemetry unavailable; displayed values may be stale.";
        } finally {
            busy = false;
        }
    }

    function renderHistory(points) {
        const body = byId("performance-history");
        body.replaceChildren();
        // Show recent samples in a compact table. A chart can use the same bounded endpoint.
        for (const point of points.slice(-12).reverse()) {
            const row = document.createElement("tr");
            for (const value of [new Date(point.minuteUtc).toLocaleString(), number(point.requests),
                number(point.failures), ms(point.meanMs), ms(point.maxMs)]) {
                const cell = document.createElement("td");
                cell.textContent = value;
                row.append(cell);
            }
            body.append(row);
        }
        byId("performance-history-empty").hidden = points.length !== 0;
    }

    window.addEventListener("DOMContentLoaded", () => {
        byId("performance-tab").addEventListener("shown.bs.tab", refresh);
        byId("performance-refresh").addEventListener("click", refresh);
        byId("performance-model").addEventListener("change", refresh);
        byId("performance-window").addEventListener("change", refresh);
        document.addEventListener("visibilitychange", refresh);
        setInterval(refresh, 60000);
    });
})();
