"use strict";
const $ = id => document.getElementById(id);
const limit = 25;
const statusLabels = {active:"正在使用", archived:"回收站", superseded:"旧版本", all:"全部记录"};
const categoryLabels = {all:"所有记忆", shared:"共享记忆", agent:"Agent 私有记忆", project:"项目空间"};
let csrf="", offset=0, total=0, category="all", status="active", scopes=[], editId=null, recycleId=null, visibilityMemory=null, visibilityRevision="", loadSequence=0;

function scopeLabel(scope) { if(scope==="shared")return "共享记忆"; if(scope.startsWith("agent:"))return "Agent 私有 · "+scope.slice(6); return "项目 · "+scope.slice(8); }
function visibilityLabel(memory) { return memory.read_agents===null?"遵循空间权限":memory.read_agents.length?"仅 "+memory.read_agents.join("、")+" 可见":"仅所有者可见"; }
function element(tag,className,text) { const node=document.createElement(tag);if(className)node.className=className;if(text!==undefined)node.textContent=text;return node; }
function message(text,error=false) { $("message").textContent=text;$("message").className=error?"error":"";$("message").hidden=false; }
function action(text,callback,className="quiet") { const button=element("button",className,text);button.type="button";button.addEventListener("click",callback);return button; }
async function api(path,body) {
  const response=await fetch(path,{method:body===undefined?"GET":"POST",credentials:"same-origin",headers:{"Content-Type":"application/json","X-Hub-CSRF":csrf},body:body===undefined?undefined:JSON.stringify(body)});
  const data=await response.json();
  if(!response.ok){if(response.status===401){$("signin").hidden=false;$("workspace").hidden=true;}throw new Error(data.error||"请求失败");}
  return data;
}
function syncNavigation() {
  for(const button of document.querySelectorAll("[data-category]")){const selected=button.dataset.category===category;button.classList.toggle("active",selected);button.setAttribute("aria-pressed",String(selected));}
  for(const button of document.querySelectorAll("[data-status]")){const selected=button.dataset.status===status;button.classList.toggle("active",selected);button.setAttribute("aria-pressed",String(selected));}
  const specific=$("scope").value;
  $("filter-summary").textContent=(specific?scopeLabel(specific):categoryLabels[category])+" · "+statusLabels[status];
}
function updateScopeOptions() {
  const previous=$("scope").value;
  const available=scopes.filter(scope=>category==="all"||(category==="shared"?scope==="shared":scope.startsWith(category+":")));
  $("scope").replaceChildren();
  const all=element("option",null,category==="all"?"所有空间":"全部"+categoryLabels[category]);all.value="";$("scope").append(all);
  for(const scope of available){const option=element("option",null,scopeLabel(scope));option.value=scope;$("scope").append(option);}
  $("scope").value=available.includes(previous)?previous:"";
  $("scope").disabled=category==="shared";
}
async function openVisibility(memory) {
  try{
    const policy=await api(`/v1/memories/${memory.id}/visibility`);
    visibilityMemory=memory;visibilityRevision=policy.revision;
    $("visibility-preview").textContent=memory.content.slice(0,180)+(memory.content.length>180?"…":"");
    const mode=policy.read_agents===null?"inherit":policy.read_agents.length?"selected":"owner";
    for(const radio of document.querySelectorAll('[name="visibility-mode"]'))radio.checked=radio.value===mode;
    $("agent-choices").replaceChildren();
    for(const agent of policy.eligible_agents){
      const label=element("label","check-row"),input=document.createElement("input");input.type="checkbox";input.value=agent.id;input.name="visible-agent";input.checked=policy.read_agents?.includes(agent.id)||false;
      label.append(input,element("span",null,agent.id),element("small",null,agent.can_write?"空间允许读写":"空间只读"));$("agent-choices").append(label);
    }
    $("agent-options").hidden=mode!=="selected";$("visibility-error").hidden=true;$("visibility-editor").showModal();
  }catch(error){message(error.message,true);}
}
function render(items) {
  const list=$("memories");list.replaceChildren();
  if(!items.length)list.append(element("div","empty",`这里暂无符合条件的${statusLabels[status]}记录。可以重置筛选，或切换左侧空间。`));
  for(const memory of items){
    const card=element("article","memory");card.dataset.memoryId=memory.id;
    const top=element("div","memory-top"),heading=element("div");heading.append(element("span","scope",scopeLabel(memory.scope)));
    if(memory.tags.includes("synthetic-test"))heading.append(element("span","tag","验收示例"));
    top.append(heading,element("span","status",statusLabels[memory.status]));
    card.append(top,element("p","content",memory.content),element("div","visibility-badge",visibilityLabel(memory)));
    card.append(element("div","metadata",`创建者 ${memory.created_by} · ${new Date(memory.created_at).toLocaleString()} · 来源 ${memory.source}`));
    card.append(element("div","metadata",`ID ${memory.id}${memory.supersedes?" · 更正自 "+memory.supersedes:""}`));
    const actions=element("div","actions");
    if(memory.status==="active"){
      actions.append(action("更正",()=>{editId=memory.id;$("edit-content").value=memory.content;$("edit-source").value="owner-correction";$("edit-error").hidden=true;$("editor").showModal();}));
    }else if(memory.status==="archived"){
      actions.append(action("恢复",async()=>{try{await api(`/v1/memories/${memory.id}/restore`,{});message("记忆已恢复，可见范围保持不变。");await load();}catch(error){message(error.message,true);}}));
    }
    actions.append(action("可见 Agent",()=>openVisibility(memory)));
    if(memory.status==="active")actions.append(action("移到回收站",()=>{recycleId=memory.id;$("recycle-confirm").showModal();},"danger"));
    card.append(actions);list.append(card);
  }
}
async function load() {
  const sequence=++loadSequence,body={query:$("query").value,status,offset,limit};
  if($("scope").value)body.scope=$("scope").value;
  if(category!=="all")body.scope_type=category;
  syncNavigation();
  const result=await api("/v1/memories/list",body);
  if(sequence!==loadSequence)return;
  total=result.total;
  if(offset>=total&&offset>0){offset=Math.max(0,Math.floor((total-1)/limit)*limit);return load();}
  render(result.items);$("count").textContent=`共 ${total} 条`;
  $("list-title").textContent=status==="all"?"全部记忆记录":status==="active"?"正在使用的记忆":status==="archived"?"回收站":"更正前的旧版本";
  $("page").textContent=total?`${Math.floor(offset/limit)+1} / ${Math.ceil(total/limit)}`:"0 / 0";
  $("previous").disabled=offset===0;$("next").disabled=offset+limit>=total;
}
function reloadFromFirstPage() { offset=0;load().catch(e=>message(e.message,true)); }
async function start() {
  try{
    const health=await api("/health");$("connection").textContent=`本地已连接 · ${health.auth_mode==="demo"?"演示认证":"Windows 用户认证"}`;
    const ticket=location.hash.slice(1);history.replaceState(null,"","/manage");
    const session=ticket?await api("/v1/ui/redeem",{ticket}):await api("/v1/ui/state");csrf=session.csrf_token;
    const identity=await api("/v1/identity");if(!identity.owner)throw new Error("需要所有者身份");
    scopes=identity.read_scopes;updateScopeOptions();$("signin").hidden=true;$("workspace").hidden=false;await load();
  }catch(error){$("signin").hidden=false;$("workspace").hidden=true;$("connection").textContent="等待所有者登录";}
}
for(const button of document.querySelectorAll("[data-category]"))button.addEventListener("click",()=>{category=button.dataset.category;updateScopeOptions();reloadFromFirstPage();});
for(const button of document.querySelectorAll("[data-status]"))button.addEventListener("click",()=>{status=button.dataset.status;reloadFromFirstPage();});
$("refresh").addEventListener("click",reloadFromFirstPage);
$("scope").addEventListener("change",reloadFromFirstPage);
$("query").addEventListener("keydown",event=>{if(event.key==="Enter")reloadFromFirstPage();});
$("clear-filters").addEventListener("click",()=>{category="all";status="active";$("query").value="";$("scope").value="";$("message").hidden=true;updateScopeOptions();reloadFromFirstPage();});
$("previous").addEventListener("click",()=>{offset=Math.max(0,offset-limit);load().catch(e=>message(e.message,true));});
$("next").addEventListener("click",()=>{offset+=limit;load().catch(e=>message(e.message,true));});
$("close-editor").addEventListener("click",()=>$("editor").close());
$("cancel-recycle").addEventListener("click",()=>$("recycle-confirm").close());
$("close-visibility").addEventListener("click",()=>$("visibility-editor").close());
for(const radio of document.querySelectorAll('[name="visibility-mode"]'))radio.addEventListener("change",()=>{$("agent-options").hidden=radio.value!=="selected";});
$("edit-form").addEventListener("submit",async event=>{event.preventDefault();try{await api(`/v1/memories/${editId}/correct`,{content:$("edit-content").value,source:$("edit-source").value});$("editor").close();message("更正已保存，原记录保留，可见 Agent 设置不变。");await load();}catch(error){$("edit-error").textContent=error.message;$("edit-error").hidden=false;}});
$("confirm-recycle").addEventListener("click",async()=>{try{await api(`/v1/memories/${recycleId}/archive`,{});$("recycle-confirm").close();message("已移到回收站，可随时恢复。");await load();}catch(error){$("recycle-confirm").close();message(error.message,true);}});
$("visibility-form").addEventListener("submit",async event=>{
  event.preventDefault();
  const mode=document.querySelector('[name="visibility-mode"]:checked').value;
  const selected=[...document.querySelectorAll('[name="visible-agent"]:checked')].map(input=>input.value);
  if(mode==="selected"&&!selected.length){$("visibility-error").textContent="请至少选择一个 Agent；如果不让任何 Agent 看见，请选“仅自己管理”。";$("visibility-error").hidden=false;return;}
  try{const result=await api(`/v1/memories/${visibilityMemory.id}/visibility`,{read_agents:mode==="inherit"?null:mode==="owner"?[]:selected,expected_revision:visibilityRevision});$("visibility-editor").close();message(`可见范围已保存，同时更新 ${result.updated_versions} 个版本。`);await load();}catch(error){$("visibility-error").textContent=error.message;$("visibility-error").hidden=false;}
});
$("logout").addEventListener("click",async()=>{await api("/v1/ui/logout",{});location.reload();});
start();
