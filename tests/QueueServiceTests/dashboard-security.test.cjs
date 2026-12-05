const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const source = fs.readFileSync(path.join(__dirname, "../../src/server/wwwroot/assets/dashboard.js"), "utf8");
function context(extra={}) {
    // Register browser startup handlers without running them in the unit-test VM.
    const ctx = vm.createContext({URL, console, window: {addEventListener() {}}, ...extra});
    vm.runInContext(source, ctx);
    return ctx;
}
test("HTML text and attributes escape delimiters", () => {
    const ctx=context();
    assert.equal(ctx.lvHtml("<&\"'>"), "&lt;&amp;&quot;&#39;&gt;");
});
test("catalog link schemes are restricted", () => {
    const ctx=context();
    assert.equal(ctx.lvCatalogLink("javascript:alert(1)"), "");
    assert.equal(ctx.lvCatalogLink("data:text/html,example"), "");
    assert.equal(ctx.lvCatalogLink("//example.org"), "");
    assert.equal(ctx.lvCatalogLink("https://example.org/?a=1&b=2"), "https://example.org/?a=1&amp;b=2");
});
test("log entries encode external text and attribute delimiters", () => {
    const ctx=context();
    ctx.addLogEntry("1' example", new Date(), "error", "' example", "<b>literal</b>\nsecond line", false);
    const html=vm.runInContext('_logEntries.get("error")[0].html',ctx);
    assert.ok(html.includes("&lt;b&gt;literal&lt;/b&gt;<br>second line"));
    assert.ok(html.includes("&#39; example"));
    assert.ok(!html.includes("<b>literal"));
});
test("canceling uninstall leaves the operation flag clear", async () => {
    const ctx=context({confirm:()=>false});
    await ctx.modifyModule("example","1.0","Uninstall","true");
    assert.equal(vm.runInContext("isModuleActionInProgress",ctx),false);
});
test("module action status is inserted as text", () => {
    let inserted;
    const ctx=context({document:{createElement:()=>({}),getElementById:()=>({replaceChildren:s=>{inserted=s;}})}});
    ctx.setModuleUpdateStatus("<b>literal</b>","info");
    assert.equal(inserted.textContent,"<b>literal</b>");
    assert.equal(inserted.className,"p-1 text-info");
});
