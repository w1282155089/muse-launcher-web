'use strict';

const $ = (s) => document.querySelector(s);
const $$ = (s) => Array.from(document.querySelectorAll(s));

// ---------- i18n ----------
const I18N = {
  zh: {
    drawer_title:'Muse 账号', accounts_count_fmt:(n)=>`${n} 个账号 · 相互隔离`,
    add_account:'添加 Muse 账号', add_account_sub:'新开一个独立无痕的 muse.ai 页面',
    drawer_footnote:'每个账号使用完全隔离的存储环境，登录后状态持久保留，账号之间互不串数据。',
    fork_tag:'魔改版',
    fork_from:'基于 seekstars306/muse-launcher-windows 改造 · 非官方',
    search_ph:'搜索名称或标签', global_settings:'全局设置', account_config:'账号配置',
    move_up:'上移', move_down:'下移', move_failed:'排序失败',
    avatar:'头像', avatar_hint:'1-2 个字符或 Emoji，可上传图片', upload_image:'上传图片', remove:'移除',
    name:'名称', proxy:'代理', detect:'探测', test:'测活',
    proxy_hint:'留空则继承全局代理（若也未设置则跟随系统网络），支持 http / https / socks5',
    tags:'标签', tags_hint:'用逗号分隔，用于搜索过滤', save:'保存', delete:'删除账号',
    empty_title:'还没有 Muse 账号', empty_sub:'每个账号都是一个完全隔离的无痕环境',
    empty_add:'添加第一个 Muse 账号', back_muse:'← 返回 Muse', open_browser:'在浏览器打开',
    status_logged:'已登录 · 独立环境', status_not_logged:'未登录 · 无痕环境',
    theme:'外观主题', theme_hint:'日夜模式，实时同步到网页', language:'界面语言',
    lang_system:'跟随系统', autoapprove:'自动审批助手',
    autoapprove_hint:'L0 关闭 / L1 前台 / L2 多账号 / L3 全后台',
    taskboard:'主任务面板', taskboard_hint:'跨账号汇总进行中 / 待审核任务',
    sharedspace:'本地共享区', sharedspace_hint:'跨账号共享工作区',
    cred_export:'加密凭证导出', cred_export_hint:'导出全部账号（含 Cookie 与代理），密码至少 8 位',
    cred_import:'加密凭证导入', cred_import_hint:'追加账号，不覆盖现有数据',
    export:'导出', import:'导入', plugins:'插件系统', plugins_hint:'自定义插件清单地址',
    done:'完成', tasks:'主任务面板', confirm_delete:'确定删除该账号及其全部隔离数据？',
    rename:'重命名', reorder:'调整顺序', created:'已创建隔离环境', saved:'已保存',
    deleted:'已删除账号', proxy_ok:'连接成功', proxy_fail:'测活失败',
    global_proxy:'全局代理', global_proxy_hint:'所有未单独配置代理的账号默认继承此代理，支持 http / https / socks5（含账号密码）',
    proxy_muse_ok:'muse.ai 可达', proxy_muse_bad:'muse.ai 不可达（代理本身正常）',
    tools:'工具', gproxy_summary:'已关闭 · 各账号用自己的代理 · 点按管理',
    gproxy_summary_on:(n)=>`已开启 · ${n} 个节点 · 点按管理`,
    macros:'宏库', macros_summary:'提示词模板一键插入',
    merge_accounts:'合并账号', merge_hint:'勾选账号后并排显示，可在同一屏对比多个会话（各自仍独立隔离）',
    global_proxy_manage:'全局代理管理', gproxy_manage_hint:'节点点按按钮使用 / 编辑 / 测活 / 删除',
    gproxy_switch:'全局代理开关', gproxy_switch_off:'已关闭', gproxy_switch_on:'已开启 · 账号留空时使用“使用中”节点',
    use:'使用', edit:'编辑', del:'删除', gproxy_add:'+ 添加全局节点（粘贴代理行）',
    gproxy_import_preset:'从当前账号预设导入', remark_ph:'备注（可选，如“备用”）',
    gp_hint:'支持 http / https / socks5 / vless（Reality、ws+tls、grpc、httpupgrade）/ vmess（ws+tls）等协议；粘贴链接后点“保存并启动”。',
    gp_address:'代理 / 节点链接',
    gp_apply:'保存并启动', gp_test:'测试代理', gp_preview:'解析预览',
    gp_history:'历史记录',
    gp_scope:'代理范围',
    gp_scope_app:'仅本应用（账号会话走内核 mixed 127.0.0.1:1081）',
    gp_scope_server:'服务端全局（订阅拉取、测活等内部出站也走代理）',
    gp_switch_scope:'切换',
    gp_core:'代理内核',
    gp_core_ok:'已安装', gp_core_running:'运行中', gp_core_missing:'未安装（点右侧安装）', gp_core_install:'安装内核',
    gp_subs:'节点订阅',
    gp_subs_hint:'支持 Base64 / 明文链接 / Clash YAML / sing-box JSON；拉取后可导入节点池',
    gp_sub_add:'添加订阅', gp_sub_refresh_all:'全部刷新', gp_sub_none:'暂无订阅',
    gp_sub_nodes:'个节点', gp_sub_refresh:'刷新', gp_sub_import:'导入节点池', gp_sub_need_url:'请填写订阅地址',
    gp_sub_expand:'点击展开节点列表', gp_sub_collapse:'点击收起节点列表',
    gp_sub_no_nodes:'该订阅暂无可用节点', gp_sub_use:'使用', gp_sub_loading:'加载节点…',
    tools_expand:'展开工具', tools_collapse:'收起工具',
    node_test:'测速', node_testing:'测速中…', node_test_all:'测速全部', clear_tests:'清除测试结果', preset_add_node:'+ 添加节点',
    gp_starting:'正在启动…', gp_applied:'已生效：', gp_via_core:'经内置内核', proxy_empty:'请填写代理或节点链接',
    proxyctl_source:'proxyctl 节点源', proxyctl_hint:'填入 proxyctl 面板地址与密码，一键拉取其节点（可选）',
    save_source:'保存来源', pull_nodes:'拉取节点',
    use_global:'全局代理', copy:'复制', qrcode:'二维码', scan_import:'扫码导入',
    node_presets:'节点预设', node_presets_hint:'把常用节点存为账号预设，点“使用”即可一键填入本账号，一次一个，不干扰全局',
    presets_none:'0 个节点', add_current:'+ 添加当前',
    preset_autosync:'节点预设上的自动同步', preset_autosync_hint:'当预设在页面上被自动切换到别的节点时同步选中项（默认关闭）',
    heartbeat:'跟随心跳（5秒探测）', heartbeat_hint:'节点被自动切换时同步当前选择项（建议开启，便于页面自动换IP）',
    diagnostics:'状态与诊断', node_health:'节点健康',
    diagnostics_hint:'5分钟窗口统计节点健康；上报失败后自动标记失活',
    refresh:'刷新状态', clear_log:'清空日志',
    diag_none:'暂无诊断记录', diag_current:'当前节点', diag_exit:'出口 IP', diag_checks:'检测次数',
    copied:'已复制', add:'添加', macro_title_ph:'标题', macro_content_ph:'提示词内容',
    macros_hint:'点击模板复制到剪贴板，可在 Muse 输入框粘贴',
    webdav_sync:'云同步', webdav_summary:'未配置 · 点按设置 WebDAV',
    webdav_summary_on:(n)=>`已配置 · 设备 ${n||'-'} · 点按管理`,
    webdav_hint:'把账号、登录态、头像与代理加密后存到 WebDAV 网盘；其他设备填相同地址与同步密码即可拉取。数据全程加密，密码不会上传。',
    webdav_url:'WebDAV 地址', webdav_url_hint:'指向一个可读写的文件路径（完整 URL），例如坚果云 / Nextcloud / 自建 WebDAV',
    webdav_account:'账号 / 密码', webdav_syncpass:'同步密码（加密用）',
    webdav_syncpass_hint:'用于本地加密快照，绝不上传。遗忘后无法恢复云端数据。',
    webdav_autosync:'自动同步', webdav_autosync_hint:'账号或登录态变化后每 30 秒自动上传',
    webdav_save:'保存配置', webdav_test:'测试连接', webdav_push:'上传到云盘', webdav_pull:'从云盘同步',
    webdav_saved:'配置已保存', webdav_pull_confirm:'从云盘同步会按名称合并账号并覆盖同名账号的登录态与配置（不会删除本地独有账号）。确定继续？',
    webdav_never:'尚未同步', webdav_device:'本机标识', webdav_last:'最近同步',
    update_title:'程序更新',
    update_summary_default:'当前版本 · 点按检查更新',
    update_summary:(v,c)=>`当前 v${v}${c?' · '+c:''} · 点按检查更新`,
    update_summary_new:(c)=>`发现新版本${c?' '+c:''} · 点按更新`,
    update_hint:'从 GitHub 仓库拉取最新代码并重新构建，完成后自动重启服务。仅本地源码 + publish 目录部署支持一键更新；Docker 部署请重新拉取源码并重建镜像。',
    update_check:'检查更新', update_checking:'正在检查更新…',
    update_apply:'立即更新', update_applying:'正在拉取并构建（约 1–2 分钟）…',
    update_current:'当前版本', update_latest:'最新版本', update_msg:'更新说明',
    update_up_to_date:'已是最新版本', update_available:'发现新版本', update_check_failed:'检查失败',
    update_dirty_note:'工作区有未提交的本地改动，请先提交或还原后再更新。',
    update_unsupported_docker:'当前为 Docker 部署且未启用宿主机更新触发器：请在宿主机安装监听脚本（docs/docker-host-update.md），或手动 git pull 后重建镜像。', update_docker_host:'Docker 部署：点击更新将通知宿主机拉取代码并重建容器，约 1–3 分钟，期间页面会短暂断开。',
    update_unsupported_hint:'当前运行目录不是源码仓库的 publish 目录，无法自动更新；请拉取源码后手动执行 dotnet publish。',
    update_confirm:'确定更新到最新版本？将拉取代码、重新构建并重启服务，期间页面会短暂断开。',
    update_restarting:'更新完成，服务正在重启…',
    update_restart_ok:'更新完成，正在刷新页面…',
    update_restart_timeout:'服务未在预期时间内恢复，请手动重启。',
    update_verify_failed:(c)=>`服务已重启但运行版本未变化（${c}），请查看更新日志或手动更新。`,
    update_failed:'更新失败', update_done:'已完成',
  },
  en: {
    drawer_title:'Muse Accounts', accounts_count_fmt:(n)=>`${n} accounts · isolated`,
    add_account:'Add Muse Account', add_account_sub:'Open a new isolated muse.ai page',
    drawer_footnote:'Each account uses a fully isolated storage environment; login persists and accounts never mix data.',
    fork_tag:'Modified',
    fork_from:'Forked from seekstars306/muse-launcher-windows · unofficial',
    search_ph:'Search name or tags', global_settings:'Global Settings', account_config:'Account Config',
    move_up:'Move up', move_down:'Move down', move_failed:'Failed to reorder',
    avatar:'Avatar', avatar_hint:'1-2 chars or Emoji, or upload an image', upload_image:'Upload image', remove:'Remove',
    name:'Name', proxy:'Proxy', detect:'Detect', test:'Test',
    proxy_hint:'Blank = inherit global proxy (or system network if unset). Supports http / https / socks5',
    tags:'Tags', tags_hint:'Comma separated, used for search', save:'Save', delete:'Delete account',
    empty_title:'No Muse accounts yet', empty_sub:'Each account is a fully isolated private environment',
    empty_add:'Add your first Muse account', back_muse:'← Back to Muse', open_browser:'Open in browser',
    status_logged:'Logged in · isolated', status_not_logged:'Not logged in · private',
    theme:'Appearance', theme_hint:'Dark/light mode, synced to the web page', language:'Language',
    lang_system:'Follow system', autoapprove:'Auto-approve assistant',
    autoapprove_hint:'L0 Off / L1 Foreground / L2 Multi-account / L3 Full background',
    taskboard:'Task board', taskboard_hint:'Cross-account running / review tasks',
    sharedspace:'Shared space', sharedspace_hint:'Cross-account shared workspace',
    cred_export:'Export encrypted credentials', cred_export_hint:'Export all accounts (cookies & proxies), password ≥ 8 chars',
    cred_import:'Import encrypted credentials', cred_import_hint:'Append accounts, never overwrite',
    export:'Export', import:'Import', plugins:'Plugin system', plugins_hint:'Custom plugin catalog URL',
    done:'Done', tasks:'Task board', confirm_delete:'Delete this account and all its isolated data?',
    rename:'Rename', reorder:'Reorder', created:'Isolated environment created', saved:'Saved',
    deleted:'Account deleted', proxy_ok:'Connected', proxy_fail:'Test failed',
    global_proxy:'Global proxy', global_proxy_hint:'Accounts without their own proxy inherit this one. Supports http / https / socks5 (with credentials)',
    proxy_muse_ok:'muse.ai reachable', proxy_muse_bad:'muse.ai unreachable (proxy itself works)',
    tools:'Tools', gproxy_summary:'Off · each account uses its own proxy · tap to manage',
    gproxy_summary_on:(n)=>`On · ${n} nodes · tap to manage`,
    macros:'Macro library', macros_summary:'One-tap prompt templates',
    merge_accounts:'Merge accounts', merge_hint:'Select accounts to view side by side; each stays isolated',
    global_proxy_manage:'Global proxy management', gproxy_manage_hint:'Tap node buttons to use / edit / test / delete',
    gproxy_switch:'Global proxy switch', gproxy_switch_off:'Off', gproxy_switch_on:'On · accounts with no proxy use the active node',
    use:'Use', edit:'Edit', del:'Delete', gproxy_add:'+ Add global node (paste proxy line)',
    gproxy_import_preset:'Import from current account presets', remark_ph:'Remark (optional, e.g. "backup")',
    gp_hint:'Supports http / https / socks5 / vless (Reality, ws+tls, grpc, httpupgrade) / vmess (ws+tls). Paste a link then tap Save & Start.',
    gp_address:'Proxy / node link',
    gp_apply:'Save & Start', gp_test:'Test proxy', gp_preview:'Preview parse',
    gp_history:'History',
    gp_scope:'Proxy scope',
    gp_scope_app:'This app only (account sessions via mixed 127.0.0.1:1081)',
    gp_scope_server:'Server-wide (internal outbound like subscriptions also proxied)',
    gp_switch_scope:'Switch',
    gp_core:'Proxy core',
    gp_core_ok:'Installed', gp_core_running:'Running', gp_core_missing:'Not installed (install on the right)', gp_core_install:'Install core',
    gp_subs:'Node subscriptions',
    gp_subs_hint:'Base64 / plain links / Clash YAML / sing-box JSON; import into the node pool after fetching',
    gp_sub_add:'Add subscription', gp_sub_refresh_all:'Refresh all', gp_sub_none:'No subscriptions',
    gp_sub_nodes:' nodes', gp_sub_refresh:'Refresh', gp_sub_import:'Import', gp_sub_need_url:'Subscription URL required',
    gp_sub_expand:'Click to expand node list', gp_sub_collapse:'Click to collapse node list',
    gp_sub_no_nodes:'No usable nodes in this subscription', gp_sub_use:'Use', gp_sub_loading:'Loading nodes…',
    tools_expand:'Expand tools', tools_collapse:'Collapse tools',
    node_test:'Test', node_testing:'Testing…', node_test_all:'Test all', clear_tests:'Clear test results', preset_add_node:'+ Add node',
    gp_starting:'Starting…', gp_applied:'Active:', gp_via_core:'via built-in core', proxy_empty:'Enter a proxy or node link',
    proxyctl_source:'proxyctl node source', proxyctl_hint:'Enter proxyctl panel URL and password to pull its nodes (optional)',
    save_source:'Save source', pull_nodes:'Pull nodes',
    use_global:'Global proxy', copy:'Copy', qrcode:'QR code', scan_import:'Scan import',
    node_presets:'Node presets', node_presets_hint:'Save frequently-used nodes as account presets; tap Use to fill this account, one at a time, without affecting global',
    presets_none:'0 nodes', add_current:'+ Add current',
    preset_autosync:'Auto-sync on presets', preset_autosync_hint:'Sync selection when a preset auto-switches nodes on the page (off by default)',
    heartbeat:'Follow heartbeat (5s probe)', heartbeat_hint:'Sync current node when it auto-switches (recommended for auto IP rotation)',
    diagnostics:'Status & diagnostics', node_health:'Node health',
    diagnostics_hint:'Node health over a 5-minute window; auto-mark inactive after failures',
    refresh:'Refresh', clear_log:'Clear log',
    diag_none:'No diagnostic records', diag_current:'Current node', diag_exit:'Exit IP', diag_checks:'Checks',
    copied:'Copied', add:'Add', macro_title_ph:'Title', macro_content_ph:'Prompt content',
    macros_hint:'Click a template to copy it to clipboard, then paste into Muse',
    webdav_sync:'Cloud sync', webdav_summary:'Not configured · tap to set up WebDAV',
    webdav_summary_on:(n)=>`Configured · device ${n||'-'} · tap to manage`,
    webdav_hint:'Accounts, login state, avatars and proxies are encrypted and stored on a WebDAV drive. Other devices with the same URL and sync password can pull them. Data is encrypted end-to-end; passwords are never uploaded.',
    webdav_url:'WebDAV URL', webdav_url_hint:'A writable file path (full URL), e.g. Nutstore / Nextcloud / self-hosted WebDAV',
    webdav_account:'Username / password', webdav_syncpass:'Sync password (encryption)',
    webdav_syncpass_hint:'Used to encrypt the local snapshot; never uploaded. All devices must match. Cannot recover cloud data if lost.',
    webdav_autosync:'Auto sync', webdav_autosync_hint:'Auto-upload every 30s when accounts or login state change',
    webdav_save:'Save config', webdav_test:'Test connection', webdav_push:'Upload to cloud', webdav_pull:'Sync from cloud',
    webdav_saved:'Config saved', webdav_pull_confirm:'Syncing from cloud merges accounts by name and overwrites login state/config for matching names (local-only accounts are kept). Continue?',
    webdav_never:'Never synced', webdav_device:'Device ID', webdav_last:'Last sync',
    update_title:'App update',
    update_summary_default:'Check for updates',
    update_summary:(v,c)=>`v${v}${c?' · '+c:''} · tap to check for updates`,
    update_summary_new:(c)=>`New version${c?' '+c:''} available · tap to update`,
    update_hint:'Pull the latest code from the GitHub repo, rebuild, then restart the service automatically. One-click update works only for a local source checkout running from the publish directory; for Docker, pull the source and rebuild the image.',
    update_check:'Check for updates', update_checking:'Checking for updates…',
    update_apply:'Update now', update_applying:'Pulling and building (about 1–2 min)…',
    update_current:'Current version', update_latest:'Latest version', update_msg:'Release notes',
    update_up_to_date:'Up to date', update_available:'New version available', update_check_failed:'Check failed',
    update_dirty_note:'The working tree has uncommitted changes. Commit or revert them before updating.',
    update_unsupported_docker:'Docker deployment without the host update watcher: install it on the host (docs/docker-host-update.md) or pull and rebuild manually.', update_docker_host:'Docker deployment: updating notifies the host to pull and rebuild the container (1–3 min, brief disconnect).',
    update_unsupported_hint:'This directory is not the publish output of a source checkout, so auto-update is unavailable. Pull the source and run dotnet publish manually.',
    update_confirm:'Update to the latest version? Code will be pulled, rebuilt, and the service restarted; the page will briefly disconnect.',
    update_restarting:'Update applied, restarting the service…',
    update_restart_ok:'Update complete, reloading…',
    update_restart_timeout:'The service did not come back in time. Please restart it manually.',
    update_verify_failed:(c)=>`The service restarted but is still not running the new build (${c}). Check the update log or update manually.`,
    update_failed:'Update failed', update_done:'Done',
  }
};
let lang = 'zh';
function t(k, ...args){ const v=(I18N[lang]||I18N.zh)[k] ?? k; return typeof v==='function'?v(...args):v; }
function applyI18n(){
  document.documentElement.lang = lang==='en'?'en':'zh-CN';
  $$('[data-i18n]').forEach(el=>el.textContent=t(el.dataset.i18n));
  $$('[data-i18n-ph]').forEach(el=>el.placeholder=t(el.dataset.i18nPh));
  syncToolsToggle();
// 返回键关闭弹窗：弹窗打开时压一条历史记录，popstate 时关掉最上层弹窗而不是离开页面
let modalHistoryDepth=0;
const modalObserver=new MutationObserver(muts=>{
  for(const m of muts){
    const el=m.target;
    if(!el.classList.contains('hidden') && !el.dataset.histPushed){
      el.dataset.histPushed='1'; modalHistoryDepth++;
      history.pushState({modal:el.id},'');
    }
    if(el.classList.contains('hidden')) delete el.dataset.histPushed;
  }
});
$$('.modal').forEach(el=>modalObserver.observe(el,{attributes:true,attributeFilter:['class']}));
window.addEventListener('popstate',()=>{
  const open=$$('.modal:not(.hidden)');
  if(!open.length) return;
  const top=open[open.length-1];
  delete top.dataset.histPushed;
  top.classList.add('hidden');
  if(top.id==='settingsModal') loadAll();
});
  updateUpdateSummary();
}

// ---------- state ----------
let accounts = [], currentId = -1, settings = {}, editingId = null;
const frames = new Map(); // id -> iframe
const state = { nodes: [], gproxyEnabled: false, mergeIds: new Set() };
let toolsCollapsed = localStorage.getItem('muse.toolsCollapsed')==='1';
const subExpanded = new Set();
const subCache = new Map(); // 订阅 id -> 节点列表
const nodeTestResults = new Map(); // `${subId}::${raw}` -> 测速结果（持久化，刷新不丢）
try{ for(const [k,v] of Object.entries(JSON.parse(localStorage.getItem('muse.nodeTests')||'{}'))) nodeTestResults.set(k,v); }catch(e){}
function saveNodeTests(){ try{ localStorage.setItem('muse.nodeTests',JSON.stringify(Object.fromEntries([...nodeTestResults].filter(([,v])=>!v.pending)))); }catch(e){} }
let updateInfo = null, updateBusy = false;

// ---------- api ----------
async function api(url, opts={}){
  const r = await fetch(url, opts);
  const ct = r.headers.get('content-type')||'';
  if(ct.includes('application/json')) return r.json();
  return r;
}
const jsonOpts=(body,method='POST')=>({method,headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});

async function toast(msg){ const el=$('#toast'); el.textContent=msg; el.classList.remove('hidden');
  clearTimeout(toast._t); toast._t=setTimeout(()=>el.classList.add('hidden'),2600); }

// ---------- 应用内对话框 ----------
// 预览面板/沙箱 iframe 会拦截浏览器原生 confirm/prompt/alert，导致按钮点了没反应。
// 这里提供应用内实现，返回 Promise，需以 await 调用。
function uiDialog({title='',message='',input=false,value='',okText, cancelText, danger=false}){
  return new Promise(resolve=>{
    const scrim=document.createElement('div'); scrim.className='scrim'; scrim.style.zIndex='4000';
    const box=document.createElement('div');
    // 注意：不能套用 .modal 类，它是全屏遮罩(inset:0)，会把内容框拉伸成整屏高。
    // 这里尺寸完全由内联样式控制，高度随内容自适应。
    box.style.cssText='position:fixed;left:50%;top:50%;right:auto;bottom:auto;transform:translate(-50%,-50%);z-index:4001;width:min(360px,90vw);max-width:calc(100vw - 32px);background:var(--surface);border:1px solid var(--border);border-radius:14px;box-shadow:var(--shadow);padding:18px 20px;color:var(--text)';
    const h=document.createElement('div'); h.style.cssText='font-size:16px;font-weight:600;margin-bottom:10px'; h.textContent=title||'';
    const p=document.createElement('div'); p.style.cssText='color:var(--muted);line-height:1.6;white-space:pre-wrap;margin-bottom:18px'; p.textContent=message||'';
    let inp=null;
    if(input){ inp=document.createElement('input'); inp.type='text'; inp.value=value||'';
      inp.style.cssText='width:100%;height:42px;border:1px solid var(--border);border-radius:10px;background:var(--surface2);color:var(--text);padding:0 12px;margin-bottom:16px'; }
    const row=document.createElement('div'); row.style.cssText='display:flex;justify-content:flex-end;gap:10px';
    const mkBtn=(txt,style)=>{const b=document.createElement('button');b.textContent=txt;b.style.cssText='padding:10px 18px;border-radius:10px;font-weight:600;'+style;return b;};
    const ok=mkBtn(okText||'确定','background:'+(danger?'var(--danger)':'var(--blue)')+';color:#fff');
    const done=(val)=>{ scrim.remove(); box.remove(); document.removeEventListener('keydown',onKey); resolve(val); };
    const onKey=(e)=>{ if(e.key==='Escape'){e.stopPropagation();done(input?null:false);} else if(e.key==='Enter'){e.stopPropagation();done(input?(inp?inp.value:''):true);} };
    const btns=[];
    if(cancelText!==null){ const cancel=mkBtn(cancelText||'取消','background:var(--surface3);color:var(--text)'); cancel.onclick=()=>done(input?null:false); btns.push(cancel); }
    ok.onclick=()=>done(input?(inp?inp.value:''):true);
    btns.push(ok);
    row.append(...btns); if(title)box.append(h); box.append(p); if(inp)box.append(inp); box.append(row);
    scrim.onclick=()=>done(input?null:false);
    document.body.append(scrim,box);
    document.addEventListener('keydown',onKey,true);
    if(inp){ inp.focus(); inp.select(); } else ok.focus();
  });
}
const uiConfirm=(message,title='')=>uiDialog({title,message});
const uiPrompt=(message,value='')=>uiDialog({message,input:true,value});
const uiAlert=(message,title='')=>uiDialog({title,message,cancelText:null});

// ---------- load ----------
async function loadAll(){
  const a = await api('/api/accounts');
  accounts = a.accounts||[]; currentId=a.currentId??-1;
  if(a.notice==='recovered') toast('账号数据已从备份恢复 / Recovered from backup');
  settings = await api('/api/settings');
  lang = settings.language==='system' ? (navigator.language.startsWith('zh')?'zh':'en') : settings.language;
  applyI18n();
  document.documentElement.dataset.theme = settings.darkTheme?'dark':'light';
  syncSettingsUI();
  renderRail(); renderDrawerList();
  // 合并视图状态
  const merge=await api('/api/merge'); state.mergeIds=new Set(merge.accountIds||[]);
  // 全局代理摘要
  const gp=await api('/api/proxy-nodes'); state.nodes=gp.nodes||[]; state.gproxyEnabled=!!gp.enabled;
  updateGproxySummary(state.nodes,state.gproxyEnabled);
  // WebDAV 同步摘要
  try{ state.webdav=await api('/api/webdav'); updateWebdavSummary(); }catch(e){}
  if(state.mergeIds.size>1) applyMergeView(); else ensureFrame();
}

// ---------- rail ----------
function avatarStyle(a){
  const p=`/api/avatars/${a.id}`;
  return a.hasImage ? `background-image:url(${p})` : '';
}
function renderRail(){
  const box=$('#railAvatars'); box.innerHTML='';
  accounts.forEach(a=>{
    const b=document.createElement('button');
    b.className='rail-avatar'+(a.id===currentId?' active':'');
    if(a.avatarImage) b.style.backgroundImage=`url(data:image/png;base64,${a.avatarImage})`;
    else b.textContent=(a.avatar||'m').slice(0,2);
    b.title=a.name;
    b.innerHTML+=`<span class="dot${a.logged?' on':''}"></span>`;
    b.onclick=()=>selectAccount(a.id);
    box.appendChild(b);
  });
}

async function selectAccount(id){
  currentId=id;
  await api(`/api/accounts/${id}/current`,{method:'POST'});
  renderRail(); renderDrawerList(); ensureFrame(); closeDrawer();
  // 刷新登录态（异步）
  api(`/api/auth/${id}`).then(r=>{
    const a=accounts.find(x=>x.id===id); if(a){a.logged=r.logged; renderRail(); renderDrawerList();}
  }).catch(()=>{});
}

// ---------- frames ----------
function ensureFrame(){
  const box=$('#frames');
  $$('.frame',box).forEach(f=>f.classList.add('hidden'));
  if(currentId<0){ $('#emptyState').classList.remove('hidden'); return; }
  $('#emptyState').classList.add('hidden');
  let f=frames.get(currentId);
  const wantSrc=`/muse/${currentId}/`;
  if(f && f.dataset.src!==wantSrc){ f.remove(); frames.delete(currentId); f=null; }
  if(!f){
    f=document.createElement('iframe');
    f.className='frame';f.setAttribute('allow','fullscreen; clipboard-read; clipboard-write');
    f.setAttribute('sandbox','allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads allow-modals allow-storage-access-by-user-activation allow-pointer-lock');
    f.dataset.src=wantSrc;
    f.src=wantSrc;
    frames.set(currentId,f); box.appendChild(f);
  }
  f.classList.remove('hidden');
  scheduleFrameEviction();
}
// 连接优化（学安卓版 WebView 池回收）：非当前账号 iframe 隐藏 60 秒后卸载，
// 避免多个账号网关长连接同时挂着互踢/抢资源；切回时重新加载，登录态在服务器不丢。
let frameEvictTimer=null;
function scheduleFrameEviction(){
  if(frameEvictTimer) clearTimeout(frameEvictTimer);
  frameEvictTimer=setTimeout(()=>{
    if(state.mergeIds && state.mergeIds.size>1) return;
    for(const [id,fr] of [...frames.entries()]){
      if(id!==currentId){ fr.remove(); frames.delete(id); }
    }
  },60000);
}

// ---------- drawer ----------
function openDrawer(){ $('#drawer').classList.remove('hidden'); $('#drawerScrim').classList.remove('hidden'); }
function closeDrawer(){ $('#drawer').classList.add('hidden'); $('#drawerScrim').classList.add('hidden'); }
function syncToolsToggle(){
  const box=$('#toolsBox'), btn=$('#toolsToggle');
  if(!box||!btn) return;
  box.classList.toggle('collapsed',toolsCollapsed);
  btn.setAttribute('aria-expanded',String(!toolsCollapsed));
  btn.title=t(toolsCollapsed?'tools_expand':'tools_collapse');
  btn.setAttribute('aria-label',btn.title);
}
function toggleTools(){
  toolsCollapsed=!toolsCollapsed;
  try{ localStorage.setItem('muse.toolsCollapsed',toolsCollapsed?'1':'0'); }catch(e){}
  syncToolsToggle();
}

function renderDrawerList(){
  const list=$('#accountList'); list.innerHTML='';
  const q=($('#searchInput').value||'').trim().toLowerCase();
  const filtered=accounts.filter(a=>!q || a.name.toLowerCase().includes(q) || (a.tags||[]).some(t=>t.toLowerCase().includes(q)));
  $('#accountsCount').textContent=t('accounts_count_fmt',accounts.length);
  filtered.forEach((a)=>{
    const row=document.createElement('div');
    row.className='acc-row'+(a.id===currentId?' active':'')+' sortable';
    row.dataset.aid=a.id;
    const av=a.avatarImage?`<div class="acc-avatar" style="background-image:url(data:image/png;base64,${a.avatarImage})"></div>`
      :`<div class="acc-avatar">${(a.avatar||'m').slice(0,2)}</div>`;
    const tags=(a.tags||[]).map(x=>`<span class="tag">${esc(x)}</span>`).join('');
    const orderBtns=q?'':`<button data-act="moveup" class="order-btn" title="${t('move_up')}" aria-label="${t('move_up')}"><svg viewBox="0 0 24 24"><path d="M12 19V5M6 11l6-6 6 6"/></svg></button>
        <button data-act="movedown" class="order-btn" title="${t('move_down')}" aria-label="${t('move_down')}"><svg viewBox="0 0 24 24"><path d="M12 5v14M6 13l6 6 6-6"/></svg></button>`;
    row.innerHTML=`${av}<div class="acc-info"><div class="acc-name">${esc(a.name)}${tags}</div>
      <div class="acc-status"><span class="dot${a.logged?' on':''}"></span>${a.logged?t('status_logged'):t('status_not_logged')}</div></div>
      <div class="acc-actions">
        ${orderBtns}
        <button data-act="config" title="${t('account_config')}"><svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3"/></svg></button>
        <button data-act="rename" title="${t('rename')}"><svg viewBox="0 0 24 24"><path d="M4 20h4L20 8l-4-4L4 16v4z"/></svg></button>
        <button data-act="delete" title="${t('delete')}"><svg viewBox="0 0 24 24"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/></svg></button>
      </div>`;
    row.onclick=async(e)=>{ const act=e.target.closest('[data-act]')?.dataset.act;
      if(act==='config'){ openConfig(a); }
      else if(act==='rename'){ const n=await uiPrompt(t('rename'),a.name); if(n?.trim()) api(`/api/accounts/${a.id}/rename`,jsonOpts({name:n.trim()})).then(()=>loadAll()); }
      else if(act==='delete'){ if(await uiConfirm(t('confirm_delete'))) api(`/api/accounts/${a.id}`,{method:'DELETE'}).then(()=>{frames.get(a.id)?.remove();frames.delete(a.id);loadAll();toast(t('deleted'));}); }
      else if(act==='moveup'){ await moveAccount(a.id,'up'); }
      else if(act==='movedown'){ await moveAccount(a.id,'down'); }
      else selectAccount(a.id);
    };
    list.appendChild(row);
  });
}
function esc(s){return String(s??'').replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));}

async function moveAccount(id, dir){
  const idx=accounts.findIndex(a=>a.id===id);
  if(idx<0) return;
  const neighbor=dir==='up'?accounts[idx-1]:accounts[idx+1];
  if(!neighbor) return;
  const after=dir==='down';
  const r=await api(`/api/accounts/${id}/move`,jsonOpts({targetId:neighbor.id,after}));
  if(r && r.ok!==false) await loadAll();
  else toast((r&&r.msg)||t('move_failed'));
}

async function addAccount(){
  const a=await api('/api/accounts',{method:'POST'});
  await loadAll(); await selectAccount(a.id); closeDrawer(); toast(t('created'));
}

// ---------- config modal ----------
function closeConfig(){ $('#configModal').classList.add('hidden'); editingId=null; }

async function saveConfig(){
  const tags=$('#cfgTags').value.split(',').map(x=>x.trim()).filter(Boolean).slice(0,12);
  let avatarImageBase64, removeAvatarImage=$('#cfgRemoveImage').dataset.removed==='1';
  const file=$('#cfgAvatarFile').files[0];
  if(file){ avatarImageBase64=await fileToBase64(file); removeAvatarImage=false; }
  const body={name:$('#cfgName').value.trim(),avatar:$('#cfgAvatar').value.trim()||'m',
    proxy:$('#cfgProxy').value.trim(),forceProxy:false,proxyEnabled:$('#cfgProxyEnabled').classList.contains('on'),tags,avatarImageBase64,removeAvatarImage};
  await api(`/api/accounts/${editingId}/config`,jsonOpts(body));
  await loadAll(); closeConfig(); toast(t('saved'));
}

function fileToBase64(file){return new Promise((res,rej)=>{const r=new FileReader();r.onload=()=>res(r.result.split(',')[1]);r.onerror=rej;r.readAsDataURL(file);});}

function renderProxyResult(el,r){
  if(r.ok){
    el.className='proxy-result ok';
    const muse = r.museReachable===undefined ? '' :
      (r.museReachable ? ` · ${t('proxy_muse_ok')}` : ` · ${t('proxy_muse_bad')}`);
    el.textContent=`${t('proxy_ok')} · ${r.ms}ms · ${r.protocol||''}${r.ip?' '+r.ip:''}${muse}${r.note?' · '+r.note:''}`;
  }else{
    el.className='proxy-result err';el.textContent=`${t('proxy_fail')}: ${r.error}`;
  }
}
async function testProxy(){
  const el=$('#proxyResult'); el.className='proxy-result'; el.textContent='Testing…';
  const r=await api('/api/proxy-test',jsonOpts({address:$('#cfgProxy').value.trim()}));
  renderProxyResult(el,r);
}

// ---------- settings ----------
function syncSettingsUI(){
  $('#setTheme').classList.toggle('on',!!settings.darkTheme);
  $('#setLanguage').value=settings.language||'system';
  $('#setAutoApprove').value=String(settings.autoApproveLevel||0);
  $('#setTaskBoard').classList.toggle('on',!!settings.taskBoardEnabled);
  $('#setSharedSpace').classList.toggle('on',!!settings.sharedSpaceEnabled);
  $('#setPluginUrl').value=settings.pluginCatalogUrl||'';
  $('#setGlobalProxy').value=settings.globalProxy||'';
  $('#gproxyResult').textContent='';$('#gproxyResult').className='proxy-result';
}
async function testGlobalProxy(){
  const el=$('#gproxyResult'); el.className='proxy-result'; el.textContent='Testing…';
  const address=$('#setGlobalProxy').value.trim();
  const r=await api('/api/proxy-test',jsonOpts({address}));
  renderProxyResult(el,r);
  if(r.ok) await pushSettings({globalProxy:address}); // 测活通过即保存
}
async function pushSettings(patch){
  settings={...settings,...patch};
  await api('/api/settings',jsonOpts(patch));
}
function openSettings(){ $('#settingsModal').classList.remove('hidden'); }
function closeSettings(){ $('#settingsModal').classList.add('hidden'); loadAll(); }

async function exportCreds(){
  const pw=$('#credPassword').value;
  if(pw.length<8){ toast('密码至少 8 位 / password ≥ 8 chars'); return; }
  const r=await fetch('/api/credentials/export',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({password:pw})});
  if(!r.ok){toast('导出失败');return;}
  const blob=await r.blob(); const a=document.createElement('a');
  a.href=URL.createObjectURL(blob); a.download='muse-credentials.musecred'; a.click();
  URL.revokeObjectURL(a.href);
}
async function importCreds(){
  const f=$('#credFile').files[0]; if(!f){toast('请选择文件');return;}
  const pw=$('#credPassword').value;
  const fd=new FormData(); fd.append('file',f); fd.append('password',pw);
  const r=await api('/api/credentials/import',{method:'POST',body:fd});
  toast(r.msg||(r.ok?'已导入':'导入失败')); if(r.ok) loadAll();
}

// ---------- task panel ----------
async function refreshTasks(){
  if($('#taskPanel').classList.contains('hidden')) return;
  const s=await api('/api/tasks'); const list=$('#taskList'); list.innerHTML='';
  (s.tasks||[]).forEach(task=>{
    const d=document.createElement('div'); d.className='task-item';
    const badge=task.state===1?'<span class="badge review">待审核</span>':task.state===2?'<span class="badge done">完成</span>':'<span class="badge run">进行中</span>';
    d.innerHTML=`<div class="t">${esc(task.title||'任务')}${badge}</div><div class="s">${esc(task.summary||'')}</div>`;
    d.onclick=()=>{selectAccount(task.accountId);};
    list.appendChild(d);
  });
  if(!(s.tasks||[]).length) list.innerHTML='<div class="s" style="color:var(--muted)">暂无任务 / No tasks</div>';
}

// ---------- 全局代理节点管理 ----------
async function openGproxyModal(){
  await loadGproxyNodes();
  await loadProxyCore();
  await loadSubscriptions();
  const cfg=await api('/api/proxyctl');
  $('#proxyctlUrl').value=cfg.url||'';
  $('#proxyctlPass').value='';
  $('#proxyctlResult').textContent='';$('#proxyctlResult').className='proxy-result';
  $('#gproxyModal').classList.remove('hidden');
}
function closeGproxyModal(){ $('#gproxyModal').classList.add('hidden'); loadAll(); }
async function loadGproxyNodes(){
  const d=await api('/api/proxy-nodes');
  state.nodes=d.nodes||[];
  state.gproxyEnabled=!!d.enabled;
  $('#gproxySwitch').classList.toggle('on',state.gproxyEnabled);
  $('#gproxySwitchState').textContent=state.gproxyEnabled?t('gproxy_switch_on'):t('gproxy_switch_off');
  const list=$('#gproxyNodes'); list.innerHTML='';
  (d.nodes||[]).forEach(n=>{
    const card=document.createElement('div');
    card.className='node-card'+(n.inUse?' inuse':'');
    const status=` <span class="status-pill ${n.status||'unknown'}">${esc(n.status||'unknown')}</span>`;
    const badge=n.inUse?`<div class="node-badge">★ ${esc(t('use')+' · '+t('gproxy_switch_on').split('·')[0].trim())}</div>`:'';
    card.innerHTML=`<div class="node-addr">${esc(n.address)}${status}</div>
      ${n.remark?`<div class="node-remark">${esc(n.remark)}</div>`:''}${badge}
      ${n.exitIp?`<div class="node-remark">出口 ${esc(n.exitIp)} · ${n.lastMs??'-'}ms</div>`:''}
      ${n.museReachable===true?`<div class="node-remark t-ok">muse.ai ✓${n.museMs?' '+n.museMs+'ms':''}</div>`
        :n.museReachable===false?`<div class="node-remark t-fail">muse.ai ✗</div>`:''}
      <div class="node-actions">
        <button class="mini-btn primary" data-a="use">${esc(t('use'))}</button>
        <button class="mini-btn" data-a="edit">${esc(t('edit'))}</button>
        <button class="mini-btn" data-a="test">${esc(t('test'))}</button>
        <button class="mini-btn" data-a="del">${esc(t('del'))}</button>
      </div>`;
    card.querySelectorAll('[data-a]').forEach(b=>b.onclick=()=>nodeAction(n,b.dataset.a,card));
    list.appendChild(card);
  });
  if(!(d.nodes||[]).length) list.innerHTML='<div class="hint-block">—</div>';
  updateGproxySummary(d.nodes||[],state.gproxyEnabled);
}
function updateGproxySummary(nodes,enabled){
  const el=$('#gproxySummary');
  if(!el)return;
  el.textContent=enabled?t('gproxy_summary_on',nodes.length):t('gproxy_summary');
}
async function nodeAction(n,act,card){
  if(act==='use'){ await api(`/api/proxy-nodes/${n.id}/use`,{method:'POST'}); await loadGproxyNodes(); toast(t('saved')); }
  else if(act==='del'){ if(!await uiConfirm(t('confirm_delete')))return; await api(`/api/proxy-nodes/${n.id}`,{method:'DELETE'}); await loadGproxyNodes(); }
  else if(act==='test'){
    const btn=card.querySelector('[data-a="test"]'); btn.textContent='…';
    const r=await api(`/api/proxy-nodes/${n.id}/test`,{method:'POST'});
    toast(r.ok?`${t('proxy_ok')} ${r.ms}ms${r.museReachable===true?` · muse.ai ✓${r.museMs?' '+r.museMs+'ms':''}`:r.museReachable===false?' · '+t('proxy_muse_bad'):''}`:`${t('proxy_fail')}: ${r.error||''}`);
    await loadGproxyNodes();
  }
  else if(act==='edit'){
    const addr=await uiPrompt(t('proxy'),n.address); if(addr===null)return;
    const remark=(await uiPrompt(t('remark_ph'),n.remark||''))||'';
    const r=await api(`/api/proxy-nodes/${n.id}/edit`,jsonOpts({address:addr.trim(),remark}));
    toast(r.ok?t('saved'):(r.msg||t('proxy_fail'))); await loadGproxyNodes();
  }
}
async function addGproxyNode(){
  const addr=await uiPrompt(t('gproxy_add'),'socks5://host:1080'); if(!addr?.trim())return;
  const remark=(await uiPrompt(t('remark_ph'),''))||'';
  const r=await api('/api/proxy-nodes',jsonOpts({address:addr.trim(),remark}));
  toast(r.ok?t('saved'):(r.msg||t('proxy_fail'))); await loadGproxyNodes();
}
async function importPresetToGlobal(){
  if(editingId==null && currentId<0){ toast(t('proxy_fail')); return; }
  const id=currentId;
  const r=await api('/api/proxy-nodes/import-presets',jsonOpts({accountId:id}));
  toast(r.msg||(r.ok?'OK':t('proxy_fail'))); await loadGproxyNodes();
}

// ---------- 多协议节点 / 代理内核 / 节点订阅 ----------
let gpCore={running:false,installed:false,scope:'app',port:1081,activeUri:'',activeName:'',lastError:'',history:[]};

function shortUri(u){ const s=String(u||''); return s.length>34? s.slice(0,34)+'…': s; }

async function loadProxyCore(){
  const d=await api('/api/proxy/status'); gpCore=d;
  $('#gpScopeText').textContent=d.scope==='server'?t('gp_scope_server'):t('gp_scope_app');
  const parts=[];
  if(d.installed){ parts.push(t('gp_core_ok')); if(d.running) parts.push(t('gp_core_running')); if(d.version) parts.push(d.version); }
  else parts.push(t('gp_core_missing'));
  if(d.lastError && !d.running) parts.push(d.lastError.slice(0,80));
  const ct=$('#gpCoreText');
  ct.textContent=parts.join(' · ');
  ct.classList.toggle('err-text',!d.installed || (!!d.lastError && !d.running));
  const log=$('#gpCoreLog');
  if((d.tail||'').trim()){ log.textContent=d.tail; log.classList.remove('hidden'); } else { log.classList.add('hidden'); }
  const items=d.history||[];
  $('#gpHistoryWrap').classList.toggle('hidden',items.length===0);
  const box=$('#gpHistory'); box.innerHTML='';
  items.forEach(u=>{
    const b=document.createElement('button');
    b.className='chip'; b.textContent=shortUri(u); b.title=u;
    b.onclick=()=>{ $('#gpUri').value=u; };
    box.appendChild(b);
  });
  if(d.activeUri && !$('#gpUri').value) $('#gpUri').value=d.activeUri;
  return d;
}

async function applyProxyUri(){
  const uri=$('#gpUri').value.trim(); const el=$('#gpResult');
  el.className='proxy-result';
  if(!uri){ el.className='proxy-result err'; el.textContent=t('proxy_empty'); return; }
  el.textContent=t('gp_starting');
  const r=await api('/api/proxy/apply',jsonOpts({uri}));
  if(!r.ok){
    el.className='proxy-result err';
    el.textContent=r.msg||t('proxy_fail');
    await loadProxyCore(); await loadGproxyNodes(); return;
  }
  el.className='proxy-result ok';
  el.textContent=`${t('gp_applied')} ${r.proxy||''}${r.requiresCore?' · '+t('gp_via_core'):''}`;
  toast(t('saved'));
  await loadProxyCore(); await loadGproxyNodes();
}

async function testProxyUri(){
  const uri=$('#gpUri').value.trim(); const el=$('#gpResult');
  el.className='proxy-result'; el.textContent='…';
  const r=await api('/api/proxy/test',jsonOpts({uri}));
  el.className='proxy-result '+(r.ok?'ok':'err');
  el.textContent=r.ok
    ? `${t('proxy_ok')} ${r.ms}ms${r.ip?' · '+r.ip:''}${r.museReachable===true?` · muse.ai ✓${r.museMs?' '+r.museMs+'ms':''}`:r.museReachable===false?' · '+t('proxy_muse_bad'):''}`
    : `${t('proxy_fail')}: ${r.error||''}`;
  await loadProxyCore();
}

async function previewProxyUri(){
  const uri=$('#gpUri').value.trim(); const el=$('#gpResult'); el.className='proxy-result';
  const r=await api('/api/proxy/parse',jsonOpts({uri}));
  if(!r.ok){ el.className='proxy-result err'; el.textContent=r.error||t('proxy_fail'); return; }
  el.className='proxy-result ok';
  const bits=[r.protocol.toUpperCase(),`${r.server}:${r.port}`,r.transport+(r.security!=='none'?'/'+r.security:'')];
  if(r.flow) bits.push(r.flow);
  if(r.serviceName) bits.push('grpc:'+r.serviceName);
  if(r.requiresCore) bits.push(t('gp_via_core'));
  if(r.note) bits.push(r.note);
  el.textContent=bits.join(' · ');
}

async function toggleProxyScope(){
  const next=gpCore.scope==='server'?'app':'server';
  const r=await api('/api/proxy/scope',jsonOpts({scope:next}));
  toast(r.ok?t(next==='server'?'gp_scope_server':'gp_scope_app'):(r.msg||t('proxy_fail')));
  await loadProxyCore();
}

async function installProxyCore(){
  const btn=$('#gpCoreInstall'); const old=btn.textContent;
  btn.disabled=true; btn.textContent='…';
  const r=await api('/api/proxy/core/install',jsonOpts({}));
  btn.disabled=false; btn.textContent=old;
  toast(r.msg||(r.ok?t('saved'):t('proxy_fail')));
  await loadProxyCore();
}

async function loadSubscriptions(){
  const d=await api('/api/subscriptions'); const list=$('#subList'); list.innerHTML='';
  const items=d.items||[];
  for(const id of [...subCache.keys()]) if(!items.some(s=>s.id===id)) subCache.delete(id);
  for(const id of [...subExpanded]) if(!items.some(s=>s.id===id)) subExpanded.delete(id);
  if(!items.length){ list.innerHTML=`<div class="hint-block">${esc(t('gp_sub_none'))}</div>`; return; }
  const jobs=[];
  items.forEach(s=>{
    const open=subExpanded.has(s.id);
    const card=document.createElement('div'); card.className='node-card sub-card'+(open?' expanded':'');
    const when=s.updatedAt?new Date(s.updatedAt).toLocaleString():'-';
    card.innerHTML=`<div class="sub-head" role="button" tabindex="0" aria-expanded="${open}" title="${esc(t(open?'gp_sub_collapse':'gp_sub_expand'))}">
        <div class="sub-head-main">
          <div class="node-addr">${esc(s.name)} <span class="status-pill ${s.lastError?'fail':'ok'}">${s.count}${esc(t('gp_sub_nodes'))}</span></div>
          <div class="node-remark">${esc(s.format||'-')} · ${esc(when)}${s.lastError?' · '+esc(s.lastError):''}</div>
        </div>
        <svg class="sub-chev" viewBox="0 0 24 24"><path d="M9 6l6 6-6 6"/></svg>
      </div>
      <div class="node-actions">
        <button class="mini-btn" data-a="refresh">${esc(t('gp_sub_refresh'))}</button>
        <button class="mini-btn primary" data-a="import">${esc(t('gp_sub_import'))}</button>
        <button class="mini-btn" data-a="testall">${esc(t('node_test_all'))}</button>
        <button class="mini-btn" data-a="del">${esc(t('del'))}</button>
      </div>
      ${open?`<div class="sub-nodes" data-sub="${esc(s.id)}"><div class="hint-block">${esc(t('gp_sub_loading'))}</div></div>`:''}`;
    const head=card.querySelector('.sub-head');
    head.onclick=()=>toggleSub(s.id);
    head.onkeydown=(e)=>{ if(e.key==='Enter'||e.key===' '){ e.preventDefault(); toggleSub(s.id); } };
    card.querySelectorAll('[data-a]').forEach(b=>b.onclick=(e)=>{ e.stopPropagation(); subAction(s,b.dataset.a,b); });
    list.appendChild(card);
    if(open) jobs.push(renderSubNodes(s.id, card.querySelector('.sub-nodes')));
  });
  await Promise.all(jobs);
}

function toggleSub(id){
  if(subExpanded.has(id)) subExpanded.delete(id); else subExpanded.add(id);
  loadSubscriptions();
}

function nodeResultHtml(res){
  if(!res) return '';
  if(res.pending) return `<span class="t-pending">${esc(t('node_testing'))}</span>`;
  if(!res.ok) return `<span class="t-fail" title="${esc(res.error||'')}">${esc(t('proxy_fail'))}${res.error?' · '+esc(res.error):''}</span>`;
  const muse=res.museReachable
    ? `<span class="t-ok">muse.ai ✓${res.museMs?' '+res.museMs+'ms':''}</span>`
    : `<span class="t-fail">muse.ai ✗</span>`;
  return `<span class="t-ok">${res.ms}ms</span> · ${muse}`;
}

async function renderSubNodes(id, box){
  if(!box) return;
  let data=subCache.get(id);
  if(!data){
    try{ data=await api(`/api/subscriptions/${id}/nodes`); subCache.set(id,data); }
    catch(e){ data={ok:false,nodes:[]}; }
  }
  if(!box.isConnected) return;
  const nodes=data.nodes||[];
  if(!nodes.length){ box.innerHTML=`<div class="hint-block">${esc(t('gp_sub_no_nodes'))}</div>`; return; }
  box.innerHTML='';
  nodes.forEach(n=>{
    const row=document.createElement('div'); row.className='sub-node';
    const name=n.name||n.raw||'-';
    const res=nodeTestResults.get(id+'::'+(n.raw||''));
    row.innerHTML=`<div class="sub-node-info"><div class="sub-node-name" title="${esc(name)}">${esc(name)}</div>
      <div class="sub-node-meta">${esc(n.summary||n.protocol||'')}</div>
      <div class="sub-node-result" data-res>${nodeResultHtml(res)}</div></div>
      <div class="sub-node-actions">
        <button class="mini-btn" data-a="test"${res?.pending?' disabled':''}>${esc(t(res?.pending?'node_testing':'node_test'))}</button>
        <button class="mini-btn" data-a="use">${esc(t('gp_sub_use'))}</button>
      </div>`;
    row.querySelector('[data-a="test"]').onclick=(e)=>{ e.stopPropagation(); testSubNode(id,n.raw||'',row); };
    row.querySelector('[data-a="use"]').onclick=(e)=>{
      e.stopPropagation();
      $('#gpUri').value=n.raw||'';
      $('#gpResult').textContent=''; $('#gpResult').className='proxy-result';
      applyProxyUri();
    };
    box.appendChild(row);
  });
}

async function testSubNode(subId, raw, row){
  if(!raw) return;
  const key=subId+'::'+raw;
  if(nodeTestResults.get(key)?.pending) return;
  nodeTestResults.set(key,{pending:true});
  const resEl=row?.querySelector?.('[data-res]');
  const btn=row?.querySelector?.('[data-a="test"]');
  if(resEl) resEl.innerHTML=nodeResultHtml({pending:true});
  if(btn){ btn.disabled=true; btn.textContent=t('node_testing'); }
  let res;
  try{
    const r=await api('/api/proxy/test',jsonOpts({uri:raw}));
    res={ok:!!r.ok, ms:r.ms||0, museReachable:r.museReachable, museMs:r.museMs||0,
      error:r.error||r.msg||'', note:r.note||''};
  }catch(e){ res={ok:false,error:e.message||String(e)}; }
  nodeTestResults.set(key,res); saveNodeTests();
  if(row?.isConnected){
    if(resEl) resEl.innerHTML=nodeResultHtml(res);
    if(btn){ btn.disabled=false; btn.textContent=t('node_test'); }
  }
}

async function runAllSubNodeTests(subId, allBtn){
  const box=document.querySelector(`.sub-nodes[data-sub="${subId}"]`);
  if(!box) return;
  const rows=Array.from(box.querySelectorAll('.sub-node'));
  if(!rows.length) return;
  const total=rows.length; let done=0, idx=0;
  if(allBtn){ allBtn.disabled=true; allBtn.textContent=`${t('node_test_all')} 0/${total}`; }
  const rowsWithRaw=[];
  const data=subCache.get(subId);
  const nodes=data?.nodes||[];
  rows.forEach((row,i)=>{ row._raw=nodes[i]?.raw||''; if(row._raw) rowsWithRaw.push(row); });
  async function worker(){
    while(idx<rowsWithRaw.length){
      const row=rowsWithRaw[idx++];
      await testSubNode(subId,row._raw,row);
      done++;
      if(allBtn && allBtn.isConnected) allBtn.textContent=`${t('node_test_all')} ${done}/${rowsWithRaw.length}`;
    }
  }
  await Promise.all(Array.from({length:Math.min(3,rowsWithRaw.length)},worker));
  if(allBtn?.isConnected){ allBtn.disabled=false; allBtn.textContent=t('node_test_all'); }
}

async function subAction(s,act,btn){
  const el=$('#subResult');
  if(act==='refresh'){
    el.className='proxy-result'; el.textContent='…';
    const r=await api(`/api/subscriptions/${s.id}/refresh`,{method:'POST'});
    el.className='proxy-result '+(r.ok?'ok':'err');
    el.textContent=r.msg||`${r.format||''} · ${r.count??0}`;
    subCache.delete(s.id);
    await loadSubscriptions();
  } else if(act==='import'){
    const r=await api(`/api/subscriptions/${s.id}/import`,{method:'POST'});
    toast(r.msg||'OK'); await loadGproxyNodes();
  } else if(act==='testall'){
    if(!subExpanded.has(s.id)){ subExpanded.add(s.id); await loadSubscriptions(); }
    const box=document.querySelector(`.sub-nodes[data-sub="${s.id}"]`);
    const cardBtn=box?.closest('.sub-card')?.querySelector('[data-a="testall"]')||btn;
    await runAllSubNodeTests(s.id,cardBtn);
  } else if(act==='del'){
    if(!await uiConfirm(t('confirm_delete')))return;
    await api(`/api/subscriptions/${s.id}`,{method:'DELETE'});
    subCache.delete(s.id); subExpanded.delete(s.id);
    await loadSubscriptions();
  }
}

async function addSubscription(){
  const url=$('#subUrl').value.trim(); const el=$('#subResult');
  if(!url){ toast(t('gp_sub_need_url')); return; }
  el.className='proxy-result'; el.textContent='…';
  const r=await api('/api/subscriptions',jsonOpts({url}));
  el.className='proxy-result '+(r.ok?'ok':'err');
  el.textContent=(r.ok?`${r.format} · ${r.count}`:(r.msg||t('proxy_fail')))
    +(((r.notes||[]).length)?' · '+r.notes[0]:'');
  if(r.ok) $('#subUrl').value='';
  await loadSubscriptions();
}

async function refreshAllSubscriptions(){
  const d=await api('/api/subscriptions'); const items=d.items||[]; let ok=0;
  for(const s of items){ const r=await api(`/api/subscriptions/${s.id}/refresh`,{method:'POST'}); if(r.ok)ok++; }
  toast(`${ok}/${items.length}`);
  await loadSubscriptions();
}

// ---------- 宏库 ----------
async function openMacroModal(){ await renderMacros(); $('#macroModal').classList.remove('hidden'); }
function closeMacroModal(){ $('#macroModal').classList.add('hidden'); }
async function renderMacros(){
  const items=await api('/api/macros'); const list=$('#macroList'); list.innerHTML='';
  items.forEach(m=>{
    const card=document.createElement('div'); card.className='macro-card';
    card.innerHTML=`<div class="node-addr">${esc(m.title)}</div><div class="node-remark">${esc(m.content)}</div>
      <div class="macro-actions">
        <button class="mini-btn primary" data-a="copy">${esc(t('copy'))}</button>
        <button class="mini-btn" data-a="edit">${esc(t('edit'))}</button>
        <button class="mini-btn" data-a="del">${esc(t('del'))}</button>
      </div>`;
    card.querySelector('[data-a="copy"]').onclick=()=>{copyText(m.content);toast(t('copied'));};
    card.querySelector('[data-a="edit"]').onclick=async()=>{
      const ti=await uiPrompt(t('macro_title_ph'),m.title); if(ti===null)return;
      const co=(await uiPrompt(t('macro_content_ph'),m.content))??m.content;
      await api(`/api/macros/${m.id}/edit`,jsonOpts({title:ti,content:co})); await renderMacros();
    };
    card.querySelector('[data-a="del"]').onclick=async()=>{ if(await uiConfirm(t('confirm_delete'))){await api(`/api/macros/${m.id}`,{method:'DELETE'});await renderMacros();} };
    list.appendChild(card);
  });
}
function copyText(s){ if(navigator.clipboard?.writeText) navigator.clipboard.writeText(s).catch(()=>{});
  else {const ta=document.createElement('textarea');ta.value=s;document.body.appendChild(ta);ta.select();try{document.execCommand('copy');}catch(e){}ta.remove();} }
async function addMacro(){
  const title=$('#macroTitle').value.trim(), content=$('#macroContent').value;
  if(!title){toast(t('proxy_fail'));return;}
  const r=await api('/api/macros',jsonOpts({title,content}));
  if(r.ok){$('#macroTitle').value='';$('#macroContent').value='';await renderMacros();toast(t('saved'));}
}

// ---------- WebDAV 云同步 ----------
function updateWebdavSummary(){
  const el=$('#webdavSummary'); if(!el)return;
  const w=state.webdav||{};
  el.textContent=w.url?t('webdav_summary_on',w.deviceId):t('webdav_summary');
}
async function openWebdavModal(){
  const w=await api('/api/webdav'); state.webdav=w;
  $('#webdavUrl').value=w.url||'';
  $('#webdavUser').value=w.username||'';
  $('#webdavPass').value='';
  $('#webdavSyncPass').value='';
  $('#webdavPass').placeholder=w.passwordSet?'•••••• (已保存，留空不改)':'密码 / 应用密码';
  $('#webdavSyncPass').placeholder=w.syncPasswordSet?(lang==='en'?'•••••• (saved, leave blank to keep)':'•••••• (已保存，留空不改)'):(lang==='en'?'At least 8 chars, same on all devices':'至少 8 位，所有设备必须一致');
  $('#webdavAutoSync').classList.toggle('on',!!w.autoSync);
  $('#webdavConfigResult').textContent=''; $('#webdavConfigResult').className='proxy-result';
  renderWebdavStatus();
  updateWebdavSummary();
  $('#webdavModal').classList.remove('hidden');
}
function closeWebdavModal(){ $('#webdavModal').classList.add('hidden'); loadAll().catch(()=>{}); }
function renderWebdavStatus(){
  const w=state.webdav||{}; const el=$('#webdavStatus');
  if(!w.url){ el.innerHTML=`<div style="color:var(--muted)">${esc(t('webdav_summary'))}</div>`; return; }
  const last=w.lastSyncAt?new Date(w.lastSyncAt).toLocaleString():t('webdav_never');
  el.innerHTML=`<div>${esc(t('webdav_device'))}: ${esc(w.deviceId||'-')}</div>`+
    `<div>${esc(t('webdav_last'))}: ${esc(last)}</div>`+
    `<div>${esc(w.lastResult||'')}</div>`;
}
function showWebdavResult(r){
  const el=$('#webdavConfigResult');
  el.className='proxy-result '+(r.ok?'ok':'err'); el.textContent=r.msg||'';
}
async function saveWebdavConfig(){
  const body={url:$('#webdavUrl').value.trim(),username:$('#webdavUser').value.trim(),autoSync:$('#webdavAutoSync').classList.contains('on')};
  const p=$('#webdavPass').value, sp=$('#webdavSyncPass').value;
  if(p) body.password=p;
  if(sp){ if(sp.length<8){ showWebdavResult({ok:false,msg:lang==='en'?'Sync password ≥ 8 chars':'同步密码至少 8 位'}); return; } body.syncPassword=sp; }
  const r=await api('/api/webdav/config',jsonOpts(body));
  showWebdavResult({ok:r.ok,msg:r.ok?t('webdav_saved'):(r.msg||'')});
  state.webdav=await api('/api/webdav'); renderWebdavStatus(); updateWebdavSummary();
}
async function webdavPush(){
  showWebdavResult({ok:true,msg:'…'});
  const r=await api('/api/webdav/push',{method:'POST'});
  showWebdavResult(r);
  state.webdav=await api('/api/webdav'); renderWebdavStatus();
}
async function webdavPull(){
  if(!await uiConfirm(t('webdav_pull_confirm')))return;
  showWebdavResult({ok:true,msg:'…'});
  const r=await api('/api/webdav/pull',{method:'POST'});
  showWebdavResult(r);
  state.webdav=await api('/api/webdav'); renderWebdavStatus();
  if(r.ok){ $$('.frame').forEach(f=>f.remove()); frames.clear(); await loadAll(); }
}

// ---------- 合并账号 ----------
async function openMergeModal(){
  const d=await api('/api/merge'); state.mergeIds=new Set(d.accountIds||[]);
  const list=$('#mergeList'); list.innerHTML='';
  accounts.forEach(a=>{
    const row=document.createElement('label'); row.className='node-card';
    row.innerHTML=`<input type="checkbox" ${state.mergeIds.has(a.id)?'checked':''}> <span class="node-addr">${esc(a.name)}</span>`;
    row.querySelector('input').onchange=(e)=>{ if(e.target.checked)state.mergeIds.add(a.id); else state.mergeIds.delete(a.id); };
    list.appendChild(row);
  });
  $('#mergeModal').classList.remove('hidden');
}
function closeMergeModal(){ $('#mergeModal').classList.add('hidden'); }
async function saveMerge(){
  await api('/api/merge',jsonOpts({accountIds:[...state.mergeIds]}));
  $('#mergeModal').classList.add('hidden'); applyMergeView(); toast(t('saved'));
}
function applyMergeView(){
  $$('.frame').forEach(f=>f.classList.add('hidden'));
  const ids=state.mergeIds?[...state.mergeIds]:[];
  if(ids.length>1){ $('#frames').classList.add('merge-mode');
    ids.forEach(id=>{ let f=frames.get(id);
      if(!f){f=document.createElement('iframe');f.className='frame';f.setAttribute('allow','fullscreen; clipboard-read; clipboard-write');f.setAttribute('sandbox','allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads allow-modals allow-storage-access-by-user-activation allow-pointer-lock');f.src=`/muse/${id}/`;frames.set(id,f);$('#frames').appendChild(f);}
      f.classList.remove('hidden'); f.classList.add('merge-tile'); });
  }else{ $('#frames').classList.remove('merge-mode'); $$('.frame').forEach(f=>f.classList.remove('merge-tile')); ensureFrame(); }
}

// ---------- 账号节点预设 / 诊断 ----------
async function openConfig(a){
  editingId=a.id;
  $('#cfgName').value=a.name||'';
  $('#cfgAvatar').value=a.avatar||'m';
  $('#cfgProxy').value=a.proxy||'';
  $('#cfgProxyEnabled').classList.toggle('on',a.proxyEnabled!==false);
  $('#cfgTags').value=(a.tags||[]).join(', ');
  $('#proxyResult').textContent=''; $('#proxyResult').className='proxy-result';
  const prev=$('#configAvatarPreview');
  if(a.avatarImage) prev.style.backgroundImage=`url(data:image/png;base64,${a.avatarImage})`;
  else { prev.style.backgroundImage=''; prev.textContent=(a.avatar||'m').slice(0,2); }
  $('#cfgRemoveImage').classList.toggle('hidden',!a.avatarImage);
  await loadPreset(a.id); await loadDiagnostics(a.id);
  $('#configModal').classList.remove('hidden');
}
async function loadPreset(id){
  const p=await api(`/api/presets/${id}`);
  $('#presetCount').textContent=`${(p.nodes||[]).length} ${t('presets_none').replace(/0\s*/,'')}`;
  $('#presetAutoSync').classList.toggle('on',!!p.autoSync);
  $('#presetHeartbeat').classList.toggle('on',p.followHeartbeat!==false);
  const list=$('#presetList'); list.innerHTML='';
  (p.nodes||[]).forEach(n=>{
    const card=document.createElement('div'); card.className='preset-card'+(n.inUse?' inuse':'');
    card.innerHTML=`<div class="node-addr">${esc(n.address)}${n.inUse?' <span class="status-pill ok">★</span>':''} <span class="status-pill ${n.status||'unknown'}">${esc(n.status||'unknown')}</span></div>
      ${n.remark?`<div class="node-remark">${esc(n.remark)}</div>`:''}
      ${n.exitIp?`<div class="node-remark">出口 ${esc(n.exitIp)} · ${n.lastMs??'-'}ms</div>`:''}
      ${n.museReachable===true?`<div class="node-remark t-ok">muse.ai ✓${n.museMs?' '+n.museMs+'ms':''}</div>`
        :n.museReachable===false?`<div class="node-remark t-fail">muse.ai ✗</div>`:''}
      <div class="preset-actions">
        <button class="mini-btn primary" data-a="use">${esc(t('use'))}</button>
        <button class="mini-btn" data-a="test">${esc(t('node_test'))}</button>
        <button class="mini-btn" data-a="del">${esc(t('del'))}</button>
      </div>`;
    card.querySelector('[data-a="use"]').onclick=async()=>{await api(`/api/presets/${id}/${n.id}/use`,{method:'POST'});$('#cfgProxy').value=n.address;await loadPreset(id);toast(t('saved'));};
    card.querySelector('[data-a="test"]').onclick=async(e)=>{e.target.textContent='…';const r=await api(`/api/presets/${id}/${n.id}/test`,{method:'POST'});toast(r.ok?`${t('proxy_ok')} ${r.ms}ms`:`${t('proxy_fail')}: ${r.error||''}`);await loadPreset(id);};
    card.querySelector('[data-a="del"]').onclick=async()=>{await api(`/api/presets/${id}/${n.id}`,{method:'DELETE'});await loadPreset(id);};
    list.appendChild(card);
  });
}
async function addCurrentPreset(){
  const addr=$('#cfgProxy').value.trim(); if(!addr){toast(t('proxy_fail'));return;}
  const r=await api(`/api/presets/${editingId}`,jsonOpts({address:addr,remark:''}));
  toast(r.ok?t('saved'):(r.msg||t('proxy_fail'))); await loadPreset(editingId);
}
async function pushPresetOptions(){
  await api(`/api/presets/${editingId}/options`,jsonOpts({
    autoSync:$('#presetAutoSync').classList.contains('on'),
    followHeartbeat:$('#presetHeartbeat').classList.contains('on'),
  }));
}
async function loadDiagnostics(id){
  const d=await api(`/api/diagnostics/${id}`);
  const info=$('#diagInfo');
  info.innerHTML=`<div>${esc(t('diag_current'))}: ${esc(d.currentProxy||'-')}</div>`+
    `<div>${esc(t('diag_checks'))}: ${(d.records||[]).length}</div>`;
  const log=$('#diagLog'); log.innerHTML='';
  (d.records||[]).slice(0,30).forEach(r=>{
    const row=document.createElement('div'); row.className='d-row '+(r.ok?'ok':'fail');
    row.textContent=`${new Date(r.ts).toLocaleString()} · ${r.node} · ${r.ms}ms${r.ip?' · '+r.ip:''}${r.note?' · '+r.note:''}`;
    log.appendChild(row);
  });
  if(!(d.records||[]).length) log.innerHTML=`<div style="color:var(--muted)">${esc(t('diag_none'))}</div>`;
}
async function refreshDiagnostics(){
  const btn=$('#diagRefresh'); btn.textContent='…';
  await api(`/api/diagnostics/${editingId}/refresh`,{method:'POST'});
  await loadDiagnostics(editingId); toast(t('refresh'));
}
async function useGlobalProxy(){ $('#cfgProxy').value=''; toast(t('gproxy_switch_on')); }
function showQr(){
  const addr=$('#cfgProxy').value.trim();
  if(!addr){toast(t('proxy_fail'));return;}
  try{
    const qr=qrcode(0,'M'); qr.addData(addr); qr.make();
    $('#qrImage').innerHTML=qr.createSvgTag(6,2);
    $('#qrScanWrap').classList.add('hidden'); $('#qrTitle').textContent=t('qrcode');
    $('#qrModal').classList.remove('hidden');
  }catch(e){toast(t('proxy_fail'));}
}
function showScan(){
  $('#qrImage').innerHTML=''; $('#qrScanWrap').classList.remove('hidden');
  $('#qrScanInput').value=''; $('#qrTitle').textContent=t('scan_import');
  $('#qrModal').classList.remove('hidden');
}
async function confirmScan(){
  const addr=$('#qrScanInput').value.trim(); if(!addr){toast(t('proxy_fail'));return;}
  $('#cfgProxy').value=addr; $('#qrModal').classList.add('hidden'); toast(t('saved'));
}

// ---------- 程序更新 ----------
const sleepMs=(ms)=>new Promise(r=>setTimeout(r,ms));
function updateUpdateSummary(){
  const el=$('#updateSummary'); if(!el) return;
  if(!updateInfo){ el.textContent=t('update_summary_default'); return; }
  if(updateInfo.updateAvailable) el.textContent=t('update_summary_new',(updateInfo.latestCommit||'').slice(0,7));
  else el.textContent=t('update_summary',updateInfo.version||'',(updateInfo.currentCommit||'').slice(0,7));
}
function renderUpdateInfo(info){
  const box=$('#updateInfo'); if(!box) return;
  if(!info){ box.innerHTML=`<div class="hint-block">${esc(t('update_checking'))}</div>`; return; }
  const short=(c)=>c?String(c).slice(0,7):'-';
  const fmt=(d)=>{ if(!d) return '-'; const x=new Date(d); return isNaN(x.getTime())?String(d):x.toLocaleString(); };
  const cur=`v${esc(info.version||'')} · ${esc(short(info.currentCommit))} · ${esc(fmt(info.currentCommitDate))}`;
  const pill=info.updateAvailable
    ? `<span class="status-pill ok">${esc(t('update_available'))}</span>`
    : (info.ok?`<span class="status-pill unknown">${esc(t('update_up_to_date'))}</span>`:`<span class="status-pill fail">${esc(t('update_check_failed'))}</span>`);
  let html=`<div class="update-row"><span>${esc(t('update_current'))}${pill}</span><b>${cur}</b></div>`;
  if(info.latestCommit){
    html+=`<div class="update-row"><span>${esc(t('update_latest'))}</span><b>${esc(short(info.latestCommit))} · ${esc(fmt(info.latestCommitDate))}</b></div>`;
    if(info.latestMessage) html+=`<div class="update-row"><span>${esc(t('update_msg'))}</span><b class="update-msg">${esc(info.latestMessage)}</b></div>`;
  }
  if(info.dirty) html+=`<div class="proxy-result err">${esc(t('update_dirty_note'))}</div>`;
  if(!info.canSelfUpdate) html+=`<div class="proxy-result">${esc(t(info.mode==='docker'?'update_unsupported_docker':'update_unsupported_hint'))}</div>`;
  else if(info.mode==='docker') html+=`<div class="proxy-result">${esc(t('update_docker_host'))}</div>`;
  if(!info.ok && info.error) html+=`<div class="proxy-result err">${esc(info.error)}</div>`;
  box.innerHTML=html;
  const apply=$('#updateApply');
  if(apply && !updateBusy) apply.disabled=!(info.ok && info.updateAvailable && info.canSelfUpdate && !info.dirty);
}
async function runUpdateCheck(){
  if(updateBusy) return;
  const checkBtn=$('#updateCheck');
  if(checkBtn) checkBtn.disabled=true;
  if(!$('#updateModal').classList.contains('hidden')) renderUpdateInfo(null);
  try{
    const r=await api('/api/update/check');
    updateInfo=r;
    if(!$('#updateModal').classList.contains('hidden')) renderUpdateInfo(r);
    updateUpdateSummary();
  }catch(e){
    updateInfo=null;
    if(!$('#updateModal').classList.contains('hidden'))
      $('#updateInfo').innerHTML=`<div class="proxy-result err">${esc(String(e.message||e))}</div>`;
    updateUpdateSummary();
  }
  if(checkBtn) checkBtn.disabled=false;
}
function openUpdateModal(){
  const res=$('#updateResult'); res.textContent=''; res.className='proxy-result';
  const logEl=$('#updateLog'); logEl.textContent=''; logEl.classList.add('hidden');
  const apply=$('#updateApply'); apply.disabled=true; apply.textContent=t('update_apply');
  $('#updateModal').classList.remove('hidden');
  renderUpdateInfo(updateInfo);
  apply.disabled=true;
  updateUpdateSummary();
  runUpdateCheck();
}
function closeUpdateModal(){ $('#updateModal').classList.add('hidden'); }
async function applyUpdate(){
  if(updateBusy) return;
  if(!updateInfo || !updateInfo.updateAvailable){ toast(t('update_up_to_date')); return; }
  if(!await uiConfirm(t('update_confirm'))) return;
  updateBusy=true;
  const apply=$('#updateApply'), checkBtn=$('#updateCheck'), res=$('#updateResult'), logEl=$('#updateLog');
  apply.disabled=true; checkBtn.disabled=true; apply.textContent=t('update_applying');
  res.className='proxy-result'; res.textContent=t('update_applying');
  logEl.textContent=''; logEl.classList.add('hidden');
  try{
    const r=await api('/api/update/apply',jsonOpts({restart:true}));
    if(!r.ok){
      updateBusy=false; apply.textContent=t('update_apply'); checkBtn.disabled=false;
      const reasons={dirty:'update_dirty_note',docker:'update_unsupported_docker',unsupported:'update_unsupported_hint'};
      const extra=reasons[r.reason]?t(reasons[r.reason]):'';
      res.className='proxy-result err';
      res.textContent=[t('update_failed'),extra||r.msg||''].filter(Boolean).join(' · ')+(extra&&r.msg?' · '+r.msg:'');
      if(r.log){ logEl.textContent=r.log; logEl.classList.remove('hidden'); }
      apply.disabled=!(updateInfo && updateInfo.ok && updateInfo.updateAvailable && updateInfo.canSelfUpdate && !updateInfo.dirty);
      return;
    }
    res.className='proxy-result ok'; res.textContent=t('update_restarting');
    if(!r.needRestart){
      updateBusy=false; apply.textContent=t('update_apply'); checkBtn.disabled=false;
      res.textContent=r.msg||t('update_done');
      await runUpdateCheck();
      return;
    }
    await waitForRestart(r.targetCommit||'');
  }catch(e){
    updateBusy=false; apply.textContent=t('update_apply'); checkBtn.disabled=false;
    res.className='proxy-result err'; res.textContent=t('update_failed')+': '+(e.message||e);
  }
}
async function waitForRestart(expected){
  const res=$('#updateResult');
  await sleepMs(3000);
  const started=Date.now();
  const want=String(expected||'').toLowerCase();
  while(Date.now()-started < 300000){
    try{
      const r=await fetch('/api/update/ping',{cache:'no-store'});
      if(r.ok){
        const d=await r.json();
        if(d && d.ok){
          const got=String(d.commit||'').toLowerCase();
          if(!want || got.startsWith(want.slice(0,7))){
            res.className='proxy-result ok'; res.textContent=t('update_restart_ok');
            await sleepMs(700);
            location.reload();
            return;
          }
          // 宿主机重建期间旧容器仍在响应，提交号未变属正常，继续等待新容器
          res.className='proxy-result'; res.textContent=t('update_restarting');
        }
      }
    }catch(e){ /* 服务重启期间连接失败属预期 */ }
    await sleepMs(1500);
  }
  res.className='proxy-result err'; res.textContent=t('update_restart_timeout');
  updateBusy=false;
  const apply=$('#updateApply');
  if(apply){ apply.textContent=t('update_apply'); apply.disabled=false; }
  const checkBtn=$('#updateCheck'); if(checkBtn) checkBtn.disabled=false;
}

// ---------- events ----------
$('#menuBtn').onclick=openDrawer;
$('#drawerClose').onclick=closeDrawer;
$('#drawerScrim').onclick=closeDrawer;
$('#railAdd').onclick=addAccount;
$('#drawerAdd').onclick=addAccount;
$('#emptyAdd').onclick=addAccount;
$('#searchInput').oninput=renderDrawerList;
$('#configBack').onclick=closeConfig;
$('#cfgSave').onclick=saveConfig;
$('#cfgTest').onclick=testProxy;
$('#cfgDetect').onclick=()=>toast('浏览器版无法扫描本机 Clash 端口，请手动填写代理地址');
// 账号配置：代理快捷操作 / 预设 / 诊断
$('#cfgUseGlobal').onclick=useGlobalProxy;
$('#cfgCopyProxy').onclick=()=>{copyText($('#cfgProxy').value.trim());toast(t('copied'));};
$('#cfgQrProxy').onclick=showQr;
$('#cfgScanProxy').onclick=showScan;
$('#cfgProxyEnabled').onclick=e=>e.currentTarget.classList.toggle('on');
$('#presetAddCurrent').onclick=addCurrentPreset;
$('#presetAddNode').onclick=async()=>{
  const addr=$('#presetNewNode').value.trim(); if(!addr){toast(t('proxy_empty'));return;}
  const r=await api(`/api/presets/${editingId}`,jsonOpts({address:addr,remark:''}));
  if(r.ok){ $('#presetNewNode').value=''; toast(t('saved')); } else toast(r.msg||t('proxy_fail'));
  await loadPreset(editingId);
};
$('#presetClearTests').onclick=async()=>{ await api(`/api/presets/${editingId}/clear-tests`,{method:'POST'}); await loadPreset(editingId); toast(t('saved')); };
$('#gproxyClearTests').onclick=async()=>{ await api('/api/proxy-nodes/clear-tests',{method:'POST'}); nodeTestResults.clear(); saveNodeTests(); await loadGproxyNodes(); toast(t('saved')); };
$('#presetAutoSync').onclick=async(e)=>{e.currentTarget.classList.toggle('on');await pushPresetOptions();};
$('#presetHeartbeat').onclick=async(e)=>{e.currentTarget.classList.toggle('on');await pushPresetOptions();};
$('#diagRefresh').onclick=refreshDiagnostics;
$('#diagClear').onclick=async()=>{await api(`/api/diagnostics/${editingId}`,{method:'DELETE'});await loadDiagnostics(editingId);toast(t('clear_log'));};
// 二维码弹窗
$('#qrBack').onclick=()=>$('#qrModal').classList.add('hidden');
$('#qrScanConfirm').onclick=confirmScan;
// 工具区
$('#toolsToggle').onclick=toggleTools;
$('#toolGlobalProxy').onclick=openGproxyModal;
$('#toolMacros').onclick=openMacroModal;
$('#toolWebdav').onclick=openWebdavModal;
$('#toolUpdate').onclick=openUpdateModal;
// 程序更新弹窗
$('#updateBack').onclick=closeUpdateModal;
$('#updateCheck').onclick=()=>runUpdateCheck();
$('#updateApply').onclick=applyUpdate;
$('#mergeBtn').onclick=openMergeModal;
// WebDAV 云同步弹窗
$('#webdavBack').onclick=closeWebdavModal;
$('#webdavDone').onclick=closeWebdavModal;
$('#webdavSave').onclick=saveWebdavConfig;
$('#webdavTest').onclick=async()=>{showWebdavResult({ok:true,msg:'…'});showWebdavResult(await api('/api/webdav/test',{method:'POST'}));};
$('#webdavPush').onclick=webdavPush;
$('#webdavPull').onclick=webdavPull;
// 全局代理管理弹窗
$('#gproxyBack').onclick=closeGproxyModal;
$('#gproxyDone').onclick=closeGproxyModal;
$('#gproxySwitch').onclick=async(e)=>{const v=!e.currentTarget.classList.contains('on');await api('/api/proxy-nodes/toggle',jsonOpts({enabled:v}));await loadGproxyNodes();};
$('#gproxyAdd').onclick=addGproxyNode;
$('#gproxyImportPreset').onclick=importPresetToGlobal;
$('#gpApply').onclick=applyProxyUri;
$('#gpTest').onclick=testProxyUri;
$('#gpParse').onclick=previewProxyUri;
$('#gpScopeBtn').onclick=toggleProxyScope;
$('#gpCoreInstall').onclick=installProxyCore;
$('#subAdd').onclick=addSubscription;
$('#subRefreshAll').onclick=refreshAllSubscriptions;
$('#proxyctlSave').onclick=async()=>{const r=await api('/api/proxyctl/config',jsonOpts({url:$('#proxyctlUrl').value.trim(),password:$('#proxyctlPass').value}));toast(r.ok?t('saved'):(r.msg||t('proxy_fail')));};
$('#proxyctlPull').onclick=async()=>{const el=$('#proxyctlResult');el.textContent='…';const r=await api('/api/proxyctl/pull',{method:'POST'});el.className='proxy-result '+(r.ok?'ok':'err');el.textContent=r.msg||(r.ok?'OK':t('proxy_fail'));if(r.ok)await loadGproxyNodes();};
// 宏库
$('#macroBack').onclick=closeMacroModal;
$('#macroDone').onclick=closeMacroModal;
$('#macroAdd').onclick=addMacro;
// 合并账号
$('#mergeBack').onclick=closeMergeModal;
$('#mergeDone').onclick=saveMerge;
$('#cfgRemoveImage').onclick=()=>{ $('#cfgRemoveImage').dataset.removed='1'; $('#cfgRemoveImage').classList.add('hidden'); $('#configAvatarPreview').style.backgroundImage=''; $('#configAvatarPreview').textContent=($('#cfgAvatar').value||'m').slice(0,2); };
$('#cfgAvatarFile').onchange=async(e)=>{const f=e.target.files[0];if(!f)return;const b64=await fileToBase64(f);$('#configAvatarPreview').style.backgroundImage=`url(data:image/png;base64,${b64})`;$('#cfgRemoveImage').dataset.removed='0';$('#cfgRemoveImage').classList.remove('hidden');};
$('#cfgDelete').onclick=async()=>{if(!await uiConfirm(t('confirm_delete')))return;await api(`/api/accounts/${editingId}`,{method:'DELETE'});frames.get(editingId)?.remove();frames.delete(editingId);closeConfig();loadAll();toast(t('deleted'));};
$('#globalSettingsBtn').onclick=openSettings;
$('#settingsBack').onclick=closeSettings;
$('#settingsClose').onclick=closeSettings;
$('#setTheme').onclick=async()=>{const v=!$('#setTheme').classList.contains('on');$('#setTheme').classList.toggle('on',v);document.documentElement.dataset.theme=v?'dark':'light';await pushSettings({darkTheme:v});toast('主题已同步到网页 / Theme synced');};
$('#setLanguage').onchange=async(e)=>{await pushSettings({language:e.target.value});lang=e.target.value==='system'?(navigator.language.startsWith('zh')?'zh':'en'):e.target.value;applyI18n();};
$('#setAutoApprove').onchange=async(e)=>pushSettings({autoApproveLevel:parseInt(e.target.value)});
$('#setTaskBoard').onclick=async()=>{const v=!$('#setTaskBoard').classList.contains('on');$('#setTaskBoard').classList.toggle('on',v);await pushSettings({taskBoardEnabled:v});if(v)$('#taskPanel').classList.remove('hidden');};
$('#setSharedSpace').onclick=async()=>{const v=!$('#setSharedSpace').classList.contains('on');$('#setSharedSpace').classList.toggle('on',v);await pushSettings({sharedSpaceEnabled:v});};
$('#setPluginUrl').onchange=async(e)=>pushSettings({pluginCatalogUrl:e.target.value.trim()});
$('#setGlobalProxy').onchange=async(e)=>pushSettings({globalProxy:e.target.value.trim()});
$('#gproxyTest').onclick=testGlobalProxy;
$('#authChange').onclick=async()=>{
  const currentPassword=$('#authCurrentPassword').value;
  const newUsername=$('#authNewUsername').value.trim();
  const newPassword=$('#authNewPassword').value;
  if(!currentPassword){toast('请输入当前密码');return;}
  if(newPassword&&newPassword.length<8){toast('新密码至少 8 位');return;}
  try{
    const r=await fetch('/api/auth/change-credentials',{method:'POST',
      headers:{'Content-Type':'application/json'},
      body:JSON.stringify({currentPassword,newUsername:newUsername||null,newPassword:newPassword||null})});
    const d=await r.json().catch(()=>({}));
    if(!r.ok||d.ok===false)throw new Error(d.msg||'修改失败');
    $('#authCurrentPassword').value='';$('#authNewPassword').value='';
    toast('账号密码已修改，下次登录请用新凭据');
  }catch(e){toast(e.message);}
};
$('#credExport').onclick=exportCreds;
$('#credImport').onclick=()=>$('#credFile').click();
$('#credFile').onchange=importCreds;
$('#taskClose').onclick=()=>$('#taskPanel').classList.add('hidden');
$('#backBtn').onclick=()=>{const f=frames.get(currentId);if(f?.contentWindow)try{f.contentWindow.history.back();}catch(e){}};
$('#forwardBtn').onclick=()=>{const f=frames.get(currentId);if(f?.contentWindow)try{f.contentWindow.history.forward();}catch(e){}};
$('#openExternalBtn').onclick=()=>window.open('https://muse.ai/','_blank','noopener');

setInterval(refreshTasks,4000);
// 心跳：账号配置弹窗开启且跟随心跳开启时，每5秒探测一次并刷新诊断
setInterval(async()=>{
  if($('#configModal').classList.contains('hidden')||editingId==null) return;
  if(!$('#presetHeartbeat').classList.contains('on')) return;
  try{ await api(`/api/diagnostics/${editingId}/refresh`,{method:'POST'}); await loadDiagnostics(editingId); }catch(e){}
},5000);
syncToolsToggle();
// 切后台恢复：手机浏览器会冻结后台页面的 JS 与 WebSocket，网关连接被挂起，
// 切回来显示「正在预热」。服务端保活保持账号环境热着，这里在切回前台时
// 主动刷新当前账号页面重连网关，避免长时间卡在预热。后台不足 20 秒不刷新。
let hiddenAt=0;
document.addEventListener('visibilitychange',()=>{
  if(document.hidden){ hiddenAt=Date.now(); return; }
  // 桌面浏览器切标签页不会冻结连接，阈值放宽到 10 分钟，避免回来就刷新丢草稿/滚动位置；
  // 移动端后台会冻结页面，保持 20 秒快速重连
  const threshold=/Mobi|Android|iPhone|iPad/i.test(navigator.userAgent)?20000:600000;
  if(!hiddenAt||Date.now()-hiddenAt<threshold) return;
  hiddenAt=0;
  const f=frames.get(currentId);
  if(!f) return;
  // 不能 location.reload()：iframe 地址已被规范化为根路径，刷新会把启动器首页刷进 iframe 套娃
  f.src=`/muse/${currentId}/`;
});
window.addEventListener('pageshow',e=>{
  if(!e.persisted) return;
  const f=frames.get(currentId);
  if(f) f.src=`/muse/${currentId}/`;
});
setTimeout(()=>{ runUpdateCheck().catch(()=>{}); }, 1500);
loadAll().catch(e=>toast('加载失败: '+e.message));

// ---- 安卓修改版功能同步（本地偏好 + 工具） ----
const XPREF='muse.xprefs';
const xprefs=()=>{try{return JSON.parse(localStorage.getItem(XPREF)||'{}')}catch{return{}}};
const xset=(k,v)=>{const p=xprefs();p[k]=v;localStorage.setItem(XPREF,JSON.stringify(p));};
function xToggle(id,key,onLabel='已开启',offLabel='已关闭',def=false){
  const el=document.getElementById('x_'+id); if(!el)return;
  const render=()=>{const v=xprefs()[key]??def;el.textContent=v?onLabel:offLabel;el.classList.toggle('primary',!!v);};
  el.onclick=()=>{xset(key,!(xprefs()[key]??def));render();applyXPrefs();if(xprefs().vibrate!==false&&navigator.vibrate)navigator.vibrate(10);};
  render();
}
function applyXPrefs(){
  const p=xprefs();
  document.documentElement.dataset.style=p.pink?'pink':'modern';
  document.body.classList.toggle('pink-fx',!!p.pink&&!!p.pinkFx);
  const fs=p.fontScale||100;
  document.querySelectorAll('iframe.frame').forEach(f=>{try{f.contentDocument.documentElement.style.fontSize=fs+'%'}catch{}});
}
xToggle('stylePink','pink','切到现代简洁','切到粉色动漫');
xToggle('pinkFx','pinkFx');
xToggle('vibrate','vibrate','已开启','已关闭',true);
xToggle('enterNewline','enterNewline','已开启','已关闭',true);
xToggle('sendDesensitize','sendDesensitize','已开启','已关闭',true);
xToggle('dnd','dnd');
xToggle('antiCapture','antiCapture');
xToggle('quotaRemind','quotaRemind','已开启','已关闭');
const xOn=(id,fn)=>{const el=document.getElementById('x_'+id);if(el)el.onclick=fn;};
xOn('fontScale',()=>{const cur=xprefs().fontScale||100;const next=cur>=150?80:cur+10;xset('fontScale',next);document.getElementById('x_fontScale').textContent=next+'%';applyXPrefs();});
document.getElementById('x_fontScale').textContent=(xprefs().fontScale||100)+'%';
xOn('findInPage',async()=>{const q=await uiPrompt('查找文字');if(!q)return;const f=document.querySelector('iframe.frame:not(.hidden)')||document.querySelector('iframe.frame');try{f.contentWindow.find(q)}catch{toast('当前页面不支持查找')}});
xOn('deepLinkAcct',async()=>{const name=await uiPrompt('深链默认账号名称（留空每次选择）',xprefs().deepLinkAcct||'');if(name!==null){xset('deepLinkAcct',name);toast('已保存');}});
xOn('dndRange',async()=>{const r=await uiPrompt('勿扰时段',xprefs().dndRange||'22:00-8:00');if(r){xset('dndRange',r);document.getElementById('x_dndRange').textContent=r;}});
document.getElementById('x_dndRange').textContent=xprefs().dndRange||'22:00-8:00';
xOn('perAcctNotify',()=>toast('分账号通知：跟随各账号通知开关'));
function xDownload(name,text,type='text/plain'){const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([text],{type}));a.download=name;a.click();}
xOn('acctBackup',async()=>{const d=await api('/api/accounts');const safe=d.accounts.map(a=>({name:a.name,proxy:a.proxy||'',tags:a.tags||[]}));xDownload('muse-accounts-backup.json',JSON.stringify(safe,null,2),'application/json');toast('已导出（不含登录态）');});
xOn('acctRestore',()=>document.getElementById('x_acctFile').click());
document.getElementById('x_acctFile').onchange=async e=>{const f=e.target.files[0];if(!f)return;try{const list=JSON.parse(await f.text());let n=0;for(const a of list){await api('/api/accounts',jsonOpts({name:a.name||'Muse'}));n++;}toast('已导入 '+n+' 个账号');await loadAll();}catch{toast('导入失败，检查 JSON 格式');}};
xOn('draftClear',()=>{Object.keys(localStorage).filter(k=>k.includes('draft')).forEach(k=>localStorage.removeItem(k));toast('草稿已清除');});
xOn('storageMgr',async()=>{if(window.caches){for(const k of await caches.keys())await caches.delete(k);}toast('网页缓存已清，登录保留');});
function xChatText(){const f=document.querySelector('iframe.frame:not(.hidden)')||document.querySelector('iframe.frame');try{return f.contentDocument.body.innerText||''}catch{return ''}}
xOn('exportChat',()=>{const t=xChatText();if(!t){toast('当前页面无可导出内容');return;}xDownload('muse-chat.md','# 对话导出\n\n'+t,'text/markdown');});
xOn('handoffPack',()=>{const t=xChatText();if(!t){toast('当前页面无可打包内容');return;}xDownload('muse-handoff.md','# 跨 AI 交接包\n\n请接手以下对话继续：\n\n'+t.slice(-8000),'text/markdown');});
xOn('diagReport',async()=>{const s=await api('/api/settings').catch(()=>({}));xDownload('muse-diagnostic.json',JSON.stringify({version:document.getElementById('updateSummary')?.textContent||'',accounts:accounts.length,settings:s,ua:navigator.userAgent,time:new Date().toISOString()},null,2),'application/json');});
xOn('firstGuide',()=>uiAlert('使用说明：左侧栏切换账号；点菜单打开账号列表；全局设置里管理代理、备份与隐私；每个账号登录态独立隔离。'));
window.addEventListener('error',e=>{const log=JSON.parse(localStorage.getItem('muse.crashLog')||'[]');log.push(new Date().toISOString()+' '+e.message);localStorage.setItem('muse.crashLog',JSON.stringify(log.slice(-50)));});
xOn('crashLog',()=>uiAlert((JSON.parse(localStorage.getItem('muse.crashLog')||'[]').join('\n'))||'暂无崩溃日志'));
xOn('clearCrashLog',()=>{localStorage.removeItem('muse.crashLog');toast('崩溃日志已清空');});
xOn('clearTitleIndex',()=>{Object.keys(localStorage).filter(k=>k.includes('title')||k.includes('index')).forEach(k=>localStorage.removeItem(k));toast('标题索引已清空');});
xOn('appLock',async()=>{const cur=xprefs().appPin;if(cur){if((await uiPrompt('输入 PIN 关闭应用锁'))===cur){xset('appPin','');toast('应用锁已关闭');}else toast('PIN 不对');}else{const pin=await uiPrompt('设置应用锁 PIN（至少4位）');if(pin&&pin.length>=4){xset('appPin',pin);toast('应用锁已开启，下次打开需输入');}}});
document.addEventListener('visibilitychange',()=>{if(xprefs().antiCapture)document.body.style.filter=document.hidden?'blur(18px)':'';});
function bootAppLock(){
  if(!xprefs().appPin){ applyXPrefs(); return; }
  uiPrompt('应用锁：输入 PIN').then(pin=>{
    if(pin!==xprefs().appPin){ document.body.innerHTML='<div style="padding:40px;text-align:center">已锁定，刷新重试</div>'; return; }
    applyXPrefs();
  });
}
bootAppLock();

window.addEventListener('message',e=>{
  if(!e.data||e.data.__musel!=='checkpoint')return;
  toast('该账号需完成安全验证：请在真实浏览器打开 muse.ai 登录验证后，再回来重登',8000);
  // 脱敏诊断上报（桥里只提取字段名与 URL host/path，服务端再二次脱敏）；
  // toast=true 记录提示已弹出，便于事后区分「响应带 URL 没接住」与「根本没 URL」
  api('/api/diag/checkpoint',jsonOpts({diag:e.data.diag||{},toast:true})).catch(()=>{});
});

// ---- 全局设置折叠分组（安卓版样式） ----
(function(){
  const body=document.querySelector('#settingsModal .modal-body'); if(!body)return;
  const groups=[
    ['外观',['访问安全','修改账号密码','外观主题','界面语言','界面风格','粉色动漫特效','震动反馈']],
    ['输入与页面',['回车换行','页内查找','页面字号','深链默认账号']],
    ['自动化',['自动审批助手','主任务面板','本地共享区','插件系统']],
    ['代理',['全局代理']],
    ['数据',['云同步','加密凭证导出','加密凭证导入','账号备份','账号备份导入','草稿保险箱','存储管理','节点配额/到期提醒','导出当前对话','跨 AI 交接包']],
    ['隐私通知',['发送前脱敏','通知勿扰','勿扰时段','分账号通知','应用锁','防截屏']],
    ['关于',['程序更新','脱敏诊断报告','首次引导','崩溃日志','清空标题索引','清空崩溃日志','仓库地址']],
  ];
  const rows=[...body.querySelectorAll(':scope > .setting-row, :scope > .tool-row')];
  const titleOf=r=>(r.querySelector('b')?.textContent||'').trim();
  const order=['外观','输入与页面','自动化','代理','数据','隐私通知','关于'];
  groups.sort((a,b)=>order.indexOf(a[0])-order.indexOf(b[0]));
  for(const [name,titles] of groups){
    const matched=rows.filter(r=>titles.includes(titleOf(r)));
    if(!matched.length)continue;
    const det=document.createElement('details');det.className='setting-group';
    const sum=document.createElement('summary');sum.textContent=name;det.appendChild(sum);
    matched.forEach(r=>det.appendChild(r));
    body.appendChild(det);
  }
})();

// ESC 关闭最上层弹窗
document.addEventListener('keydown',e=>{
  if(e.key!=='Escape')return;
  const open=[...document.querySelectorAll('.modal:not(.hidden)')];
  if(!open.length)return;
  const top=open[open.length-1]; top.classList.add('hidden');
  if(top.id==='settingsModal')loadAll();
});
