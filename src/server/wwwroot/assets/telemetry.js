(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const number = n => Number.isFinite(n) ? n.toLocaleString(undefined, { maximumFractionDigits: 1 }) : "—";
    const ms = n => Number.isFinite(n) ? number(n) + " ms" : "—";
    const memory = n => Number.isFinite(n) ? number(n / 1073741824) + " GiB" : "—";
    const percent = n => Number.isFinite(n) ? number(n) + "%" : "—";
    let busy = false;
    let refreshPending = false;

    async function get(path) {
        const response = await fetch(apiServiceUrl + "/v1/server/telemetry" + path,
            { cache: "no-store", signal: AbortSignal.timeout(10000) });
        if (!response.ok) throw new Error("HTTP " + response.status);
        return response.json();
    }

    function visible() {
        return !document.hidden && byId("performance-panel").classList.contains("active");
    }

    // Draw directly into SVG: no chart dependency, no extra network requests.
    function chart(id, points, capturedUtc, minutes, timeField, lines, unit) {
        const host = byId(id);
        host.replaceChildren();
        const end = Date.parse(capturedUtc);
        const start = end - Number(minutes) * 60000;
        const samples = points.map(point => ({ point, time: Date.parse(point[timeField]) }))
            .filter(sample => Number.isFinite(sample.time) && sample.time >= start && sample.time <= end);
        const values = samples.flatMap(({point}) => lines.map(line => line.value(point))).filter(Number.isFinite);
        if (!values.length || !Number.isFinite(end)) {
            host.textContent = "No samples available for this window.";
            return;
        }
        const ns = "http://www.w3.org/2000/svg";
        const svg = document.createElementNS(ns, "svg");
        svg.setAttribute("viewBox", "0 0 760 200");
        svg.setAttribute("width", "100%");
        svg.setAttribute("role", "img");
        svg.setAttribute("aria-label", lines.map(line => line.label).join(" and ") + " over the selected time window");
        const left = 68, right = 744, top = 12, bottom = 166;
        const max = Math.max(1, ...values) * 1.05;
        const x = time => left + (time - start) / (end - start) * (right - left);
        const y = value => bottom - value / max * (bottom - top);
        const add = (tag, attrs, text) => {
            const el = document.createElementNS(ns, tag);
            for (const [key, value] of Object.entries(attrs)) el.setAttribute(key, String(value));
            if (text !== undefined) el.textContent = text;
            svg.append(el);
            return el;
        };
        for (let i = 0; i <= 4; i++) {
            const value = max * i / 4;
            add("line", {x1:left, x2:right, y1:y(value), y2:y(value), stroke:"currentColor", opacity:0.14});
            add("text", {x:left-8, y:y(value)+4, "text-anchor":"end", fill:"currentColor", "font-size":11}, number(value)+unit);
        }
        for (let i = 0; i <= 4; i++) {
            const time = start + (end-start)*i/4;
            add("text", {x:x(time), y:185, "text-anchor":i===0?"start":i===4?"end":"middle", fill:"currentColor", "font-size":11},
                new Date(time).toLocaleTimeString([], {hour:"2-digit", minute:"2-digit"}));
        }
        for (const line of lines) {
            let previous = null;
            for (const sample of samples) {
                const value = line.value(sample.point);
                if (!Number.isFinite(value)) { previous = null; continue; }
                const current = {x:x(sample.time), y:y(value), time:sample.time};
                // Missing minutes are gaps, not zero activity or interpolated samples.
                if (previous && current.time - previous.time <= 90000)
                    add("line", {x1:previous.x,y1:previous.y,x2:current.x,y2:current.y,stroke:line.color,"stroke-width":1.5});
                const dot = add("circle", {cx:current.x,cy:current.y,r:1.8,fill:line.color});
                const tip = document.createElementNS(ns,"title");
                tip.textContent = line.label + ": " + number(value) + unit + " · " + new Date(sample.time).toLocaleString();
                dot.append(tip);
                previous = current;
            }
        }
        host.append(svg);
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
        const workers = Array.isArray(last.workers) ? last.workers : [];
        const workerTable = byId("performance-workers");
        workerTable.replaceChildren();
        for (const worker of workers) {
            const row = document.createElement("tr");
            for (const value of [worker.moduleId, worker.pid, memory(worker.workingSetBytes), percent(worker.cpuPercent),
                worker.observedReplacements == null ? "—" : number(worker.observedReplacements)]) {
                const cell = document.createElement("td");
                cell.textContent = value == null ? "—" : String(value);
                row.append(cell);
            }
            workerTable.append(row);
        }
        byId("performance-workers-empty").hidden = workers.length !== 0;
        byId("performance-quota").textContent = Number.isFinite(last.cgroupCpuQuotaCores)
            ? percent(last.cgroupCpuPercent == null ? null : last.cgroupCpuPercent / last.cgroupCpuQuotaCores)
                + " of " + number(last.cgroupCpuQuotaCores) + "-core quota" : "Quota unavailable";
        byId("performance-limit").textContent = Number.isFinite(last.cgroupMemoryLimitBytes)
            ? "Limit: " + memory(last.cgroupMemoryLimitBytes) : "Limit unavailable";
        byId("performance-uptime").textContent = Number.isFinite(data.uptimeSeconds)
            ? Math.floor(data.uptimeSeconds / 86400) + "d " + Math.floor(data.uptimeSeconds / 3600 % 24)
                + "h " + Math.floor(data.uptimeSeconds / 60 % 60) + "m" : "—";
    }

    function renderIndicators(key, history, resources) {
        const host = byId("performance-indicators");
        host.replaceChildren();
        const warnings = [];
        const recent = (data, field, from, to) => {
            const end = Date.parse(data.capturedUtc);
            return (data.points || []).filter(p => {
                const age = (end - Date.parse(p[field])) / 60000;
                return age >= from && age < to;
            });
        };
        const totals = points => points.reduce((a, p) => {
            if (Number.isFinite(p.requests) && p.requests > 0 && Number.isFinite(p.meanMs)) {
                a.count += p.requests;
                a.latency += p.requests * p.meanMs;
                a.failures += Number.isFinite(p.failures) ? p.failures : 0;
            }
            return a;
        }, {count:0, latency:0, failures:0});
        const now = totals(recent(history, "minuteUtc", 0, 10));
        const before = totals(recent(history, "minuteUtc", 10, 40));
        const failureSeries = /^queue:.*:(admission-timeout|response-timeout|caller-cancelled)$/.test(key);
        const roundTrip = key && !key.startsWith("queue:") && !/:(inference|processing)$/.test(key) && key !== "(other)";
        let evaluated = false;
        if (roundTrip && now.count >= 20 && before.count >= 40) {
            evaluated = true;
            const current = now.latency / now.count, baseline = before.latency / before.count;
            if (current >= baseline * 1.5 && current - baseline >= 50)
                warnings.push("Selected series latency is " + ms(current) + " versus " + ms(baseline) + " in the preceding 30 minutes.");
        }
        if (roundTrip && now.count >= 20) {
            evaluated = true;
            if (now.failures >= 3 && now.failures / now.count >= 0.05)
                warnings.push("Selected series failure rate is " + percent(100 * now.failures / now.count) + " over the last 10 minutes.");
        }
        if (failureSeries && now.count >= 3)
            warnings.push(number(now.count) + " events in the selected timeout/cancellation series over the last 10 minutes.");
        const recentResources = recent(resources, "timestampUtc", 0, 10);
        const pressure = recentResources.filter(p => Number.isFinite(p.cgroupMemoryBytes)
            && Number.isFinite(p.cgroupMemoryLimitBytes) && p.cgroupMemoryLimitBytes > 0);
        if (pressure.length >= 5) {
            evaluated = true;
            if (pressure.slice(-5).every(p => p.cgroupMemoryBytes / p.cgroupMemoryLimitBytes >= 0.85))
                warnings.push("Cgroup memory has been at or above 85% of its reported limit for five recent samples.");
        }
        const oldResources = recent(resources, "timestampUtc", 30, 60);
        const avgMemory = points => {
            const values = points.map(p => p.cgroupMemoryBytes).filter(Number.isFinite);
            return values.length >= 5 ? values.reduce((a,b)=>a+b,0)/values.length : null;
        };
        const oldMem = avgMemory(oldResources), newMem = avgMemory(recentResources);
        if (oldMem !== null && newMem !== null && oldMem > 0) {
            evaluated = true;
            if (newMem >= oldMem * 1.25 && newMem - oldMem >= 268435456)
                warnings.push("Recent cgroup memory is " + memory(newMem) + " versus " + memory(oldMem) + " 30–60 minutes ago. This can reflect model loading or caching, not necessarily a leak.");
        }
        if (!warnings.length) {
            host.textContent = evaluated ? "No configured warning thresholds exceeded in available samples." : "Collecting sufficient samples to evaluate trends.";
            return;
        }
        for (const warning of warnings) {
            const item = document.createElement("div");
            item.className = "text-warning mb-1";
            item.textContent = warning;
            host.append(item);
        }
    }

    async function refresh() {
        if (!visible()) return;
        if (busy) { refreshPending = true; return; }
        busy = true;
        const status = byId("performance-status");
        try {
            const minutes = byId("performance-window").value;
            const [summary, resources] = await Promise.all([get(""), get("/resources?minutes=" + minutes)]);
            if (!visible()) return;
            if (minutes !== byId("performance-window").value) { refreshPending = true; return; }
            renderStatistics(summary);
            renderResources(resources);
            const key = byId("performance-model").value;
            const history = key ? await get("/history?series=" + encodeURIComponent(key) + "&minutes=" + minutes) : { points: [] };
            if (!visible()) return;
            if (minutes !== byId("performance-window").value || key !== byId("performance-model").value) {
                refreshPending = true;
                return;
            }
            renderHistory(history.points || []);
            renderIndicators(key, history, resources);
            chart("performance-latency-chart", history.points || [], history.capturedUtc, minutes, "minuteUtc", [
                {label:"Mean", color:"#36a2eb", value:p=>p.meanMs},
                {label:"Maximum", color:"#e5a33b", value:p=>p.maxMs}
            ], " ms");
            chart("performance-cpu-chart", resources.points || [], resources.capturedUtc, minutes, "timestampUtc", [
                {label:"Cgroup CPU", color:"#36a2eb", value:p=>p.cgroupCpuPercent},
                {label:"Server CPU", color:"#e5a33b", value:p=>p.cpuPercent},
                {label:"Workers CPU", color:"#5edbcc", value:p=>p.workerCpuPercent}
            ], "%");
            chart("performance-memory-chart", resources.points || [], resources.capturedUtc, minutes, "timestampUtc", [
                {label:"Cgroup memory", color:"#36a2eb", value:p=>Number.isFinite(p.cgroupMemoryBytes)?p.cgroupMemoryBytes/1073741824:null},
                {label:"Server memory", color:"#e5a33b", value:p=>Number.isFinite(p.workingSetBytes)?p.workingSetBytes/1073741824:null},
                {label:"Workers memory", color:"#5edbcc", value:p=>Number.isFinite(p.workerWorkingSetBytes)?p.workerWorkingSetBytes/1073741824:null}
            ], " GiB");
            status.textContent = "Updated " + new Date().toLocaleTimeString();
        } catch (error) {
            status.textContent = "Telemetry unavailable; displayed values may be stale.";
        } finally {
            busy = false;
            if (refreshPending) {
                refreshPending = false;
                if (visible()) void refresh();
            }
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

    let overviewBusy = false;
    async function refreshOverview() {
        if (overviewBusy || document.hidden || !byId("status-panel").classList.contains("active")) return;
        overviewBusy = true;
        try {
            const summary = await get("");
            if (document.hidden || !byId("status-panel").classList.contains("active")) return;
            const totals = summary.visionTotals;
            if (!totals || !["requests", "successes", "failures"].every(key => Number.isSafeInteger(totals[key]) && totals[key] >= 0)
                || totals.requests !== totals.successes + totals.failures) throw new Error("Missing or invalid vision totals");
            for (const key of ["requests", "successes", "failures"])
                byId("overview-" + key).textContent = totals[key].toLocaleString();
            byId("overview-mean").textContent = ms(totals.meanMs);
            byId("overview-status").textContent = "Updated " + new Date().toLocaleTimeString();
        } catch (error) {
            byId("overview-status").textContent = "Statistics unavailable; values may be stale.";
        } finally {
            overviewBusy = false;
        }
    }

    window.addEventListener("DOMContentLoaded", () => {
        byId("performance-tab").addEventListener("shown.bs.tab", refresh);
        byId("performance-refresh").addEventListener("click", refresh);
        byId("performance-model").addEventListener("change", refresh);
        byId("performance-window").addEventListener("change", refresh);
        document.addEventListener("visibilitychange", refresh);
        byId("status-tab").addEventListener("shown.bs.tab", refreshOverview);
        document.addEventListener("visibilitychange", refreshOverview);
        setInterval(refreshOverview, 15000);
        void refreshOverview();
        setInterval(() => { if (!busy) void refresh(); }, 60000);
    });
})();
