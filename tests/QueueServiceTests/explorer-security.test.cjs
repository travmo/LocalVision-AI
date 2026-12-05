const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const source = fs.readFileSync(path.join(__dirname, "../../src/server/wwwroot/assets/explorer.js"), "utf8");
function fixture() {
    const result = {innerHTML:""};
    const image = {width:200,height:100,naturalWidth:200,naturalHeight:100,src:'blob:example" & value',style:{}};
    const mask = {style:{},innerHTML:""};
    const status = {replaceChildren(node){this.child=node;}};
    const elements={results:result,imgResult:image,imgMask:mask,status};
    const ctx=vm.createContext({console, document:{getElementById:id=>elements[id],createElement:()=>({})}});
    vm.runInContext(source,ctx);
    return {ctx,result,image,mask,status};
}
test("result metadata and errors are displayed literally", () => {
    const {ctx,result}=fixture();
    ctx.displayBaseResults({success:false,error:"<b>error</b>",moduleId:"<i>module</i>",processedBy:"a&b",timestampUTC:'"time"'});
    assert.ok(result.innerHTML.includes("&lt;b&gt;error&lt;/b&gt;"));
    assert.ok(result.innerHTML.includes("&lt;i&gt;module&lt;/i&gt;"));
    assert.ok(result.innerHTML.includes("a&amp;b"));
    assert.ok(result.innerHTML.includes("&quot;time&quot;"));
});
test("prediction label is escaped while confidence remains formatted", () => {
    const {ctx,result}=fixture();
    ctx.showPredictionSummary({predictions:[{label:"<b>label</b>",confidence:0.9}]});
    assert.ok(result.innerHTML.includes("&lt;b&gt;label&lt;/b&gt;"));
    assert.ok(result.innerHTML.includes("90%"));
});
test("bounding-box and segmentation labels and image attributes are encoded", () => {
    const {ctx,mask}=fixture();
    const predictions=[{label:"<b>label</b>",confidence:0.9,x_min:1,y_min:2,x_max:10,y_max:20,mask:[[1,2],[10,2],[10,20]]}];
    for(const render of [ctx.showResultsBoundingBoxes,ctx.showResultsMasks]){
        render(predictions);
        assert.ok(mask.innerHTML.includes("&lt;b&gt;label&lt;/b&gt;"));
        assert.ok(mask.innerHTML.includes('xlink:href="blob:example&quot; &amp; value"'));
        assert.ok(!mask.innerHTML.includes("<b>label"));
    }
});
test("status uses textContent and restricts style variants", () => {
    const {ctx,status}=fixture();
    ctx.showLogOutput("<b>literal</b>","info");
    assert.equal(status.child.textContent,"<b>literal</b>");
    assert.equal(status.child.className,"text-info");
    ctx.showLogOutput("message","unexpected");
    assert.equal(status.child.className,undefined);
});
