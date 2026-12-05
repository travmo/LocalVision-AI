(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const number = n => Number.isFinite(n) ? n.toLocaleString(undefined, { maximumFractionDigits: 1 }) : "—";
    const ms = n => Number.isFinite(n) ? number(n) + " ms" : "—";
    const memory = n => Number.isFinite(n) ? (n < 1073741824 ? number(n / 1048576) + " MiB" : number(n / 1073741824) + " GiB") : "—";
    const timingSeries = key => key === "(other)" || /:(inference|processing)$/i.test(key);
    const queueSeries = key => /^queue:/i.test(key);
    const seriesGroup = key => queueSeries(key) ? 2 : timingSeries(key) ? 1 : 0;
    const sortSeries = (a,b) => seriesGroup(a)-seriesGroup(b) || a.localeCompare(b);
    const friendlyModule = id => id === "ObjectDetectionYOLOv5Net" ? "Object Detection (YOLOv5 .NET)" : id;
    const uptime = (start, end) => {
        const seconds = (Date.parse(end)-Date.parse(start))/1000;
        if (!Number.isFinite(seconds) || seconds < 0) return "—";
        return (seconds >= 86400 ? Math.floor(seconds/86400)+"d " : "") +
            (seconds >= 3600 ? Math.floor(seconds/3600)%24+"h " : "") + Math.floor(seconds/60)%60+"m";
    };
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
    function chart(id, points, capturedUtc, minutes, timeField, lines, unit, intervalSeconds = 60) {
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
        const compact = Number.isFinite(host.clientWidth) && host.clientWidth > 0 && host.clientWidth < 520;
        const width = compact ? Math.max(260,host.clientWidth) : 760;
        const height = compact ? 220 : 200;
        svg.setAttribute("viewBox", "0 0 "+width+" "+height);
        svg.setAttribute("class","lv-performance-plot");
        svg.setAttribute("width", "100%");
        svg.setAttribute("role", "img");
        svg.setAttribute("aria-label", lines.map(line => line.label).join(" and ") + " over the selected time window");
        const left = compact ? 65 : 68, right = width-16, top = 12, bottom = height-34;
        const peak = values.reduce((a,b)=>Math.max(a,b),0);
        const target = Math.max(0.0001, peak * 1.05 / 4);
        const magnitude = Math.pow(10, Math.floor(Math.log10(target)));
        const step = [1,2,2.5,5,10].find(n=>n*magnitude>=target)*magnitude;
        const max = step*4;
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
        const ticks = compact ? 2 : 4;
        for (let i = 0; i <= ticks; i++) {
            const time = start + (end-start)*i/ticks;
            add("text", {x:x(time), y:height-15, "text-anchor":i===0?"start":i===ticks?"end":"middle", fill:"currentColor", "font-size":11},
                Number(minutes) > 1440 ? new Date(time).toLocaleDateString([], {month:"short",day:"numeric"}) : new Date(time).toLocaleTimeString([], {hour:"2-digit", minute:"2-digit"}));
        }
        for (const line of lines) {
            let previous = null;
            for (const sample of samples) {
                const value = line.value(sample.point);
                if (!Number.isFinite(value)) { previous = null; continue; }
                const current = {x:x(sample.time), y:y(value), time:sample.time};
                // Missing minutes are gaps, not zero activity or interpolated samples.
                if (previous && current.time - previous.time <= intervalSeconds * 1500)
                    add("line", {x1:previous.x,y1:previous.y,x2:current.x,y2:current.y,stroke:line.color,"stroke-width":1.5});
                const dot = add("circle", {cx:current.x,cy:current.y,r:1.8,fill:line.color});
                const tip = document.createElementNS(ns,"title");
                tip.textContent = line.label + ": " + number(value) + unit + " · " + new Date(sample.time).toLocaleString();
                dot.append(tip);
                previous = current;
            }
        }
        // A full plot-width hit area works in Safari without relying on tiny native SVG title targets.
        const hoverable = samples.filter(s => lines.some(line => Number.isFinite(line.value(s.point))))
            .sort((a,b)=>a.time-b.time);
        const cursor = add("line",{x1:left,x2:left,y1:top,y2:bottom,stroke:"currentColor",
            "stroke-dasharray":"4 3",opacity:0,"pointer-events":"none"});
        const hit = add("rect",{x:left,y:top,width:right-left,height:bottom-top,fill:"transparent",
            "pointer-events":"all",tabindex:0,"aria-label":"Explore recorded chart samples using left and right arrow keys"});
        const details = document.createElement("div");
        details.className = "lv-chart-details";
        const hint = "Hover or tap near a sample to inspect it.";
        details.textContent = hint;
        let index = -1;
        const reset = (message = hint) => {
            index = -1;
            cursor.setAttribute("opacity","0");
            details.textContent = message;
        };
        const show = i => {
            const sample = hoverable[i];
            if (!sample) { reset(); return; }
            index = i;
            cursor.setAttribute("x1",String(x(sample.time)));
            cursor.setAttribute("x2",String(x(sample.time)));
            cursor.setAttribute("opacity","0.65");
            details.textContent = new Date(sample.time).toLocaleString() + " · " + lines.map(line => {
                const value = line.value(sample.point);
                return line.label + ": " + (Number.isFinite(value) ? number(value)+unit : "—");
            }).join(" · ");
        };
        const inspect = event => {
            const matrix = svg.getScreenCTM();
            if (!matrix) return;
            const pointer = svg.createSVGPoint();
            pointer.x = event.clientX; pointer.y = event.clientY;
            const position = pointer.matrixTransform(matrix.inverse());
            if (position.x < left || position.x > right || position.y < top || position.y > bottom) { reset(); return; }
            const time = start + (position.x-left)/(right-left)*(end-start);
            let lo=0, hi=hoverable.length;
            while(lo<hi) { const mid=(lo+hi)>>>1; if(hoverable[mid].time<time) lo=mid+1; else hi=mid; }
            let nearest = Math.min(lo,hoverable.length-1);
            if(nearest>0 && Math.abs(hoverable[nearest-1].time-time)<Math.abs(hoverable[nearest].time-time)) nearest--;
            // Do not imply a value exists in a large gap. Allow a small visual hit tolerance.
            const tolerance = Math.max(intervalSeconds*750,(end-start)*8/(right-left));
            if (!hoverable[nearest] || Math.abs(hoverable[nearest].time-time)>tolerance) {
                reset("No recorded sample near this time."); return;
            }
            show(nearest);
        };
        let touchSelection = false;
        hit.addEventListener("pointermove",event=>{
            if (event.pointerType !== "touch") { touchSelection = false; inspect(event); }
        });
        hit.addEventListener("pointerdown",event=>{
            touchSelection = event.pointerType === "touch";
            if (!touchSelection) inspect(event);
        });
        hit.addEventListener("pointerup",event=>{
            if (event.pointerType === "touch") { touchSelection = true; inspect(event); }
        });
        hit.addEventListener("pointercancel",()=>{ touchSelection = false; reset(); });
        hit.addEventListener("pointerleave",()=>{ if (!touchSelection) reset(); });
        svg.addEventListener("contextmenu",event=>event.preventDefault());
        svg.addEventListener("selectstart",event=>event.preventDefault());
        hit.addEventListener("blur",()=>reset());
        hit.addEventListener("keydown",event=>{
            if(event.key!=="ArrowLeft" && event.key!=="ArrowRight") return;
            event.preventDefault();
            show(index<0 ? (event.key==="ArrowLeft"?hoverable.length-1:0) :
                Math.max(0,Math.min(hoverable.length-1,index+(event.key==="ArrowLeft"?-1:1))));
        });
        host.append(svg);
        host.append(details);
    }

    // Keep native table semantics on desktop; mobile CSS displays the same cells as labeled cards.
    function labelCells(row, labels) {
        for (let i=0;i<row.children.length;i++) row.children[i].setAttribute("data-label",labels[i]);
    }

    function renderStatistics(data, archivedSeries = []) {
        const tbody = byId("performance-series");
        tbody.replaceChildren();
        const entries = Object.entries(data.series || {}).sort(([a], [b]) => sortSeries(a,b));
        const select = byId("performance-model");
        const previous = select.value;
        select.replaceChildren();
        const groups = ["Inference models", "Internal timing and other metrics", "Queue metrics"].map(label => {
            const group = document.createElement("optgroup");
            group.label = label;
            return group;
        });
        const keys = [];
        const addOption = (key, archived) => {
            const option = document.createElement("option");
            option.value = key;
            option.textContent = key + (archived ? " (archive)" : "");
            groups[seriesGroup(key)].append(option);
            keys.push(key);
        };
        for (const [key, stats] of entries) {
            const row = document.createElement("tr");
            for (const value of [key, number(stats.requests), number(stats.failures), ms(stats.meanMs),
                ms(stats.p95UpperBoundMs), ms(stats.maxMs)]) {
                const cell = document.createElement("td");
                cell.textContent = value;
                row.append(cell);
            }
            labelCells(row,["Series","Operations","Failures","Average","P95 upper bound","Max"]);
            tbody.append(row);
            addOption(key, false);
        }
        for (const key of archivedSeries.slice().sort(sortSeries)) {
            if (entries.some(([live]) => live.toLowerCase() === key.toLowerCase())) continue;
            addOption(key, true);
        }
        for (const group of groups) if (group.children.length) select.append(group);
        if (!keys.length) {
            const empty = document.createElement("option");
            empty.value = "";
            empty.textContent = "No series available";
            select.append(empty);
        }
        select.disabled = keys.length === 0;
        select.value = keys.includes(previous) ? previous : keys.slice().sort(sortSeries)[0] || "";
        byId("performance-empty").hidden = entries.length !== 0;
    }

    function renderResources(data) {
        const points = data.points || [];
        const last = points[points.length - 1] || {};
        byId("performance-collecting").hidden = points.length !== 0;
        byId("performance-cpu").textContent = percent(last.cgroupCpuPercent);
        byId("performance-memory").textContent = memory(last.cgroupMemoryBytes);
        byId("performance-process").textContent = memory(last.workingSetBytes);
        byId("performance-process-cpu").textContent = percent(last.cpuPercent);
        const workers = Array.isArray(last.workers) ? last.workers : [];
        const workerTable = byId("performance-workers");
        workerTable.replaceChildren();
        for (const worker of workers) {
            const row = document.createElement("tr");
            for (const value of [friendlyModule(worker.moduleId), worker.pid, uptime(worker.startedUtc, last.timestampUtc), memory(worker.workingSetBytes), percent(worker.cpuPercent),
                worker.observedReplacements == null ? "—" : number(worker.observedReplacements)]) {
                const cell = document.createElement("td");
                cell.textContent = value == null ? "—" : String(value);
                row.append(cell);
            }
            labelCells(row,["Module","PID","Uptime","Memory (RSS)","CPU","Observed replacements"]);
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

    // The archive and live API remain separate; current-session alerts never use coarse history.
    function combineHistory(archived, live, field, cutoff, intervalSeconds, capturedUtc, minutes, latency) {
        const start = Math.floor(Date.parse(capturedUtc)/60000)*60000 - (Number(minutes)-1)*60000;
        const end = Date.parse(capturedUtc);
        const step = intervalSeconds * 1000;
        const boundary = Date.parse(cutoff);
        const fields = ["cpuPercent","workingSetBytes","managedHeapBytes","cgroupCpuPercent","cgroupMemoryBytes","workerWorkingSetBytes","workerCpuPercent"];
        const buckets = new Map();
        for (const p of live) {
            const t = Date.parse(p[field]);
            if (!Number.isFinite(t) || t < start || t > end || (Number.isFinite(boundary) && t < boundary)) continue;
            // Clamp the first live bucket to the coverage boundary to keep its point separate from the preceding archived bucket.
            const bin = Math.max(start + Math.floor((t-start)/step)*step, Number.isFinite(boundary) ? boundary : start);
            if (!buckets.has(bin)) buckets.set(bin, {count:0,successes:0,total:0,max:0,sums:{},counts:{}});
            const b = buckets.get(bin);
            if (latency) {
                if (!Number.isFinite(p.requests) || p.requests <= 0 || !Number.isFinite(p.meanMs)) continue;
                b.count += p.requests; b.successes += p.successes ?? (p.requests-(p.failures||0));
                b.total += p.requests*p.meanMs; b.max = Math.max(b.max,p.maxMs||0);
            } else {
                for (const key of fields) if (Number.isFinite(p[key])) {
                    b.sums[key]=(b.sums[key]||0)+p[key]; b.counts[key]=(b.counts[key]||0)+1;
                }
            }
        }
        const points = archived.slice();
        for (const [t,b] of buckets) {
            if (latency && b.count === 0) continue;
            const p = {[field]:new Date(t).toISOString()};
            if (latency) Object.assign(p,{requests:b.count,successes:b.successes,failures:b.count-b.successes,meanMs:b.total/b.count,maxMs:b.max});
            else for (const key of fields) p[key]=b.counts[key]?b.sums[key]/b.counts[key]:null;
            points.push(p);
        }
        return points.sort((a,b)=>Date.parse(a[field])-Date.parse(b[field]));
    }

    // Limit historical analysis reads to once every five minutes per visible dashboard.
    let trendFetchedAt = 0;
    async function refreshMemoryTrends() {
        if (Date.now() - trendFetchedAt < 300000) return;
        trendFetchedAt = Date.now();
        const status = byId("performance-trends-status");
        const body = byId("performance-trends");
        try {
            const data = await get("/memory-trends");
            if (!visible()) { trendFetchedAt = 0; return; }
            if (!Array.isArray(data.workers)) throw new Error("Invalid memory trends");
            body.replaceChildren();
            const states = {
                "insufficient-data":"Insufficient data",
                "observing":"Observing",
                "no-threshold-exceeded":"No threshold exceeded",
                "growth-advisory":"Sustained growth advisory"
            };
            for (const worker of data.workers) {
                const row = document.createElement("tr");
                const state = data.incomplete && worker.state === "no-threshold-exceeded"
                    ? "Archive incomplete" : states[worker.state] || "Unavailable";
                const mib = n => Number.isFinite(n) ? number(n/1048576) + " MiB" : "—";
                const signed = (n, suffix) => Number.isFinite(n) ? (n>0?"+":"") + number(n) + suffix : "—";
                for (const value of [friendlyModule(worker.moduleId), worker.pid, mib(worker.baselineBytes), mib(worker.recentBytes),
                    signed(worker.mibPerDay," MiB/day"), signed(worker.changePercent,"%"), number(worker.coveredHours),
                    state]) {
                    const cell = document.createElement("td");
                    cell.textContent = value == null ? "—" : String(value);
                    row.append(cell);
                }
                labelCells(row,["Module","PID","Baseline","Recent","Growth rate","Change","Covered hours","Assessment"]);
                body.append(row);
            }
            status.textContent = (data.workers.length ? "Updated " + new Date(data.capturedUtc).toLocaleString()
                : "No current worker measurements available.") + (data.incomplete ? " Archive incomplete; advisories may be unavailable." : "");
        } catch {
            status.textContent = "Memory trends unavailable; displayed values may be stale.";
            // Retry on the next normal refresh rather than retaining a failed query for five minutes.
            trendFetchedAt = 0;
        }
    }

    async function refresh() {
        if (!visible()) return;
        if (busy) { refreshPending = true; return; }
        busy = true;
        const status = byId("performance-status");
        try {
            const minutes = byId("performance-window").value;
            const liveMinutes = Math.min(Number(minutes), 1440);
            const selected = byId("performance-model").value;
            const [summary, resources] = await Promise.all([get(""), get("/resources?minutes=" + liveMinutes)]);
            if (!visible()) return;
            if (minutes !== byId("performance-window").value) { refreshPending = true; return; }
            // Query once with the selected series (or first live series); archive-only model discovery also works after a restart.
            let wanted = selected || Object.keys(summary.series || {}).sort(sortSeries)[0] || "";
            let archive = null;
            let archiveFailed = false;
            try {
                archive = await get("/archive?minutes=" + minutes + "&series=" + encodeURIComponent(wanted));
            } catch { archiveFailed = true; }
            if (!visible()) return;
            if (minutes !== byId("performance-window").value || selected !== byId("performance-model").value) { refreshPending = true; return; }
            renderStatistics(summary, archive?.series || []);
            renderResources(resources);
            const key = byId("performance-model").value;
            if (archive && key && key.toLowerCase() !== wanted.toLowerCase()) {
                try { archive = await get("/archive?minutes=" + minutes + "&series=" + encodeURIComponent(key)); }
                catch { archive = null; archiveFailed = true; }
            }
            const history = key ? await get("/history?series=" + encodeURIComponent(key) + "&minutes=" + liveMinutes) : { points: [] };
            if (!visible()) return;
            if (minutes !== byId("performance-window").value || key !== byId("performance-model").value) {
                refreshPending = true;
                return;
            }
            const captured = archive?.capturedUtc || resources.capturedUtc || history.capturedUtc;
            const interval = archive?.intervalSeconds || 60;
            const latencyPoints = archive ? combineHistory(archive.latency || [], history.points || [], "minuteUtc", archive.liveCoverageStartUtc, interval, captured, minutes, true) : history.points || [];
            const resourcePoints = archive ? combineHistory(archive.resources || [], resources.points || [], "timestampUtc", archive.liveCoverageStartUtc, interval, captured, minutes, false) : resources.points || [];
            renderHistory(latencyPoints);
            renderIndicators(key, history, resources);
            byId("performance-history-resolution").textContent = "Historical interval: " + (interval/60) + " min. Resource values are sample averages; latency means are request-weighted." + (archiveFailed ? " Archive unavailable; showing live data only." : archive?.truncated || archive?.skippedFiles ? " Archive incomplete; some data may be missing." : "");
            chart("performance-latency-chart", latencyPoints, captured, minutes, "minuteUtc", [
                {label:"Mean", color:"#36a2eb", value:p=>p.meanMs},
                {label:"Maximum", color:"#e5a33b", value:p=>p.maxMs}
            ], " ms", interval);
            chart("performance-cpu-chart", resourcePoints, captured, minutes, "timestampUtc", [
                {label:"Container CPU", color:"#36a2eb", value:p=>p.cgroupCpuPercent},
                {label:"Server CPU", color:"#e5a33b", value:p=>p.cpuPercent},
                {label:"Workers (total)", color:"#5edbcc", value:p=>p.workerCpuPercent}
            ], "%", interval);
            const memoryPeak = resourcePoints.reduce((peak,p)=>Math.max(peak,...[p.cgroupMemoryBytes,p.workingSetBytes,p.workerWorkingSetBytes].filter(Number.isFinite)),0);
            const memoryDivisor = memoryPeak < 1073741824 ? 1048576 : 1073741824;
            chart("performance-memory-chart", resourcePoints, captured, minutes, "timestampUtc", [
                {label:"Container memory", color:"#36a2eb", value:p=>Number.isFinite(p.cgroupMemoryBytes)?p.cgroupMemoryBytes/memoryDivisor:null},
                {label:"Server memory", color:"#e5a33b", value:p=>Number.isFinite(p.workingSetBytes)?p.workingSetBytes/memoryDivisor:null},
                {label:"Workers (total)", color:"#5edbcc", value:p=>Number.isFinite(p.workerWorkingSetBytes)?p.workerWorkingSetBytes/memoryDivisor:null}
            ], memoryDivisor === 1048576 ? " MiB" : " GiB", interval);
            status.textContent = "Updated " + new Date().toLocaleTimeString();
            await refreshMemoryTrends();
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
            labelCells(row,["Time","Operations","Failures","Average","Max"]);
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

    async function exportCsv() {
        const button = byId("performance-export");
        const status = byId("performance-export-status");
        const kind = byId("performance-export-kind").value;
        const series = byId("performance-model").value;
        const minutes = byId("performance-window").value;
        if (kind === "inference" && !series) { status.textContent = "Select an inference series first."; return; }
        button.disabled = true;
        status.textContent = "Preparing CSV…";
        try {
            const response = await fetch(apiServiceUrl + "/v1/server/telemetry/export?kind=" + encodeURIComponent(kind) +
                "&minutes=" + encodeURIComponent(minutes) + "&series=" + encodeURIComponent(series),
                {cache:"no-store",signal:AbortSignal.timeout(60000)});
            if (!response.ok) throw new Error("HTTP "+response.status);
            const blob = await response.blob();
            const url = URL.createObjectURL(blob);
            const link = document.createElement("a");
            link.href = url;
            link.download = "localvision-"+kind+"-"+new Date().toISOString().replace(/[:.]/g,"-")+".csv";
            document.body.append(link);
            link.click();
            link.remove();
            setTimeout(()=>URL.revokeObjectURL(url),1000);
            status.textContent = "CSV prepared. UTC timestamps; missing values are blank.";
        } catch {
            status.textContent = "CSV export unavailable or exceeds limits. Retry or select a shorter window.";
        } finally { button.disabled = false; }
    }

    window.addEventListener("DOMContentLoaded", () => {
        byId("performance-tab").addEventListener("shown.bs.tab", refresh);
        byId("performance-refresh").addEventListener("click", refresh);
        byId("performance-export").addEventListener("click", exportCsv);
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
