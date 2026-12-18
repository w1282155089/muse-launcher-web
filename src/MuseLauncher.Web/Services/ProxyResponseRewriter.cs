using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 反向代理响应改写：
/// - 剥离 X-Frame-Options / CSP frame-ancestors，使上游页面可在 iframe 中显示
/// - Location / Refresh / Link 等头里的相对与白名单绝对地址改写为代理路径，
///   跨域登录跳转（auth.muse.ai / Meta / Facebook / Google / Apple）不逃出会话
/// - HTML 头部注入 &lt;base&gt; + 路由桥：页面 JS 发出的根相对/绝对请求
///   （fetch / XHR / WebSocket / EventSource / 表单 / 链接 / 弹窗）统一改写到
///   本账号代理前缀；不改写 HTML 属性，避免与 RSC 数据不一致导致水合失败
/// - 注入主题同步、自动审批、任务探针脚本（复用 Core 生成的脚本）
/// </summary>
public static class ProxyResponseRewriter
{
    private static readonly HashSet<string> StripHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "X-Frame-Options",
        "Content-Security-Policy",
        "Content-Security-Policy-Report-Only",
        "Referrer-Policy",      // 统一改为 same-origin，保证根相对请求仍带 /muse/{id} Referer
        "Content-Encoding",     // 已由 HttpClient 解压
        "Content-Length",       // 由 Kestrel 重新计算
        "Content-Type",         // 由代理层按改写后的内容重新设置
        "Transfer-Encoding",
        "Set-Cookie",           // 由隔离 CookieContainer 处理
        "Clear-Site-Data",      // 不能让上游清掉启动器自身的 Cookie
        "Connection",
        "Keep-Alive",
        "Proxy-Authenticate",
        "Proxy-Authorization",
        "TE",
        "Trailer",
        "Upgrade",
    };

    public static void SanitizeResponseHeaders(HttpResponseMessage upstream, HttpContext ctx,
        long accountId, string currentHost)
    {
        var isHtml = upstream.Content.Headers.ContentType?.MediaType
            ?.Equals("text/html", StringComparison.OrdinalIgnoreCase) == true;

        void Copy(string key, IEnumerable<string> values)
        {
            if (StripHeaders.Contains(key)) return;
            // HTML 被注入改写过，旧校验器会让浏览器拿 304 用未改写的缓存版本
            if (isHtml && (key.Equals("ETag", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase))) return;
            if (key.Equals("Location", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Content-Location", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers[key] = UpstreamProxy.ToProxyUrl(values.FirstOrDefault(), accountId, currentHost);
                return;
            }
            if (key.Equals("Refresh", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers[key] = RewriteRefresh(values.FirstOrDefault() ?? "", accountId, currentHost);
                return;
            }
            if (key.Equals("Link", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers[key] = values
                    .Select(v => Regex.Replace(v, @"<([^>]+)>",
                        m => "<" + UpstreamProxy.ToProxyUrl(m.Groups[1].Value, accountId, currentHost) + ">"))
                    .ToArray();
                return;
            }
            ctx.Response.Headers[key] = values.ToArray();
        }

        foreach (var h in upstream.Headers) Copy(h.Key, h.Value);
        foreach (var h in upstream.Content.Headers) Copy(h.Key, h.Value);
        // 站点页面同源子请求（根相对资源 / API）仍携带页面路径，供后端兜底路由识别账号
        ctx.Response.Headers["Referrer-Policy"] = "same-origin";
    }

    private static string RewriteRefresh(string value, long accountId, string currentHost)
    {
        var m = Regex.Match(value, @"^(\s*\d+\s*;\s*url\s*=\s*)(.+)$", RegexOptions.IgnoreCase);
        return m.Success
            ? m.Groups[1].Value + UpstreamProxy.ToProxyUrl(m.Groups[2].Value.Trim().Trim('\'', '"'), accountId, currentHost)
            : value;
    }

    /// <summary>只改写 HTML；其余内容由调用方流式透传，不整包缓冲（流式聊天/大 chunk 不被拖住）。</summary>
    public static async Task<(byte[] bytes, string contentType)> RewriteHtmlAsync(
        Stream stream, string? contentType, long accountId, string currentHost,
        string intendedPath, InjectSettings inject)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        var ct = contentType ?? "text/html; charset=utf-8";
        var text = Encoding.UTF8.GetString(ms.ToArray());

        // 注意：不改写页面 HTML 属性中的 URL，也不在 HTML 文本里替换绝对地址。
        // 改写后的 DOM 会与流式 RSC 数据不一致，React 水合失败 → 页面按钮/输入框全部失去交互。
        // 路由由 <base> + 注入脚本 + 服务端兜底中间件共同完成。
        text = Regex.Replace(text, @"<meta[^>]+http-equiv=['""]?X-Frame-Options['""]?[^>]*>", "", RegexOptions.IgnoreCase);
        // meta refresh 跳转同样不能逃出代理
        text = Regex.Replace(text,
            @"(<meta[^>]+http-equiv=['""]?refresh['""]?[^>]*content=['""]\s*\d+\s*;\s*url\s*=\s*)([^'"">]+)",
            m => m.Groups[1].Value + UpstreamProxy.ToProxyUrl(m.Groups[2].Value, accountId, currentHost),
            RegexOptions.IgnoreCase);

        var accountPrefix = UpstreamProxy.AccountPrefix(accountId);
        var currentPrefix = UpstreamProxy.PrefixForHost(accountId, currentHost);
        var headInject = $"<base href=\"{currentPrefix}/\">"
            + "<script data-muse-web-bridge>" + BuildRoutingBridgeScript(accountId, currentHost, intendedPath) + "</script>";
        // 只匹配真正的 <head> 标签（不能误伤 <header>，否则 DOM 错乱、React 无法水合）
        var headTag = Regex.Match(text, @"<head(?:\s[^>]*)?>", RegexOptions.IgnoreCase);
        text = headTag.Success
            ? text.Insert(headTag.Index + headTag.Length, headInject)
            : headInject + text;

        var bodyTags = "";
        // Next.js App Router 按 window.location.pathname 匹配路由；代理前缀 /muse/{id}/ 会被当成
        // 未知路由。必须在水合完成后再 router.replace(真实路径)：水合前改 URL 会造成 RSC/HTML
        // 不一致（React #418），水合后替换则路由正常。真实路径由服务端注入，不再靠猜页面文案。
        if (currentPrefix == accountPrefix)
            bodyTags += "<script data-muse-route-fix>" + BuildRouteFixScript(accountPrefix, intendedPath) + "</script>";
        var scripts = BuildInjectionScripts(inject);
        if (!string.IsNullOrEmpty(scripts))
            bodyTags += "<script data-muse-web-bridge-body>" + scripts + "</script>";
        if (bodyTags.Length > 0)
        {
            text = text.Contains("</body>", StringComparison.OrdinalIgnoreCase)
                ? Regex.Replace(text, @"</body>", _ => bodyTags + "</body>", RegexOptions.IgnoreCase)
                : text + bodyTags;
        }

        return (Encoding.UTF8.GetBytes(text), ct);
    }

    private static string BuildRouteFixScript(string accountPrefix, string intendedPath)
    {
        var prefixJson = JsonSerializer.Serialize(accountPrefix);
        var pathJson = JsonSerializer.Serialize(string.IsNullOrEmpty(intendedPath) ? "/" : intendedPath);
        // 路由桥在 <head> 最前面已把地址规范化为真实路径（Next 水合/路由看到的是 / 而不是
        // /muse/{id}/），这里在页面稳定后用原生 replaceState 把代理前缀恢复回去（不触发
        // Next 路由）；若仍显示 404，再用「规范化 + popstate」逼 App Router 重新匹配，
        // 最多重试 3 次。window.next.router 是 Pages Router 的 API，App Router 上不存在，
        // 此前只靠它导致登录后停在「找不到页面」。
        return "(function(){var P=" + prefixJson + ",want=" + pathJson + ";var n=0,tries=0,done=false;"
            + "function nativeReplace(url){try{var f=window.__museNativeReplaceState;"
            + "if(f)f(history.state,'',url);else history.replaceState(history.state,'',url);}catch(e){}}"
            + "function is404(){var txt=document.body&&document.body.innerText?document.body.innerText:'';"
            + "return txt.indexOf('找不到页面')>=0||txt.indexOf('Not Found')>=0;}"
            + "var t=setInterval(function(){if(done)return;n++;"
            + "try{var settled=document.readyState==='complete'&&n>8;"
            + "if(!settled&&!is404()){if(n>300)clearInterval(t);return;}"
            + "if(is404()&&tries<3){tries++;"
            + "nativeReplace(want+location.search+location.hash);"
            + "try{window.dispatchEvent(new PopStateEvent('popstate',{state:history.state}));}catch(e){}"
            + "try{var r=window.next&&window.next.router;"
            + "if(r&&typeof r.replace==='function')r.replace(want+location.search+location.hash);}catch(e){}"
            + "n=0;return;}"
            + "done=true;clearInterval(t);"
            + "if(location.pathname===want)nativeReplace(P+(want==='/'?'/':want)+location.search+location.hash);"
            + "}catch(e){}if(n>300)clearInterval(t);},200);})();";
    }

    /// <summary>
    /// 注入到 &lt;head&gt; 最前面的路由桥。页面脚本常直接请求根相对路径（/_next/*、/api/*）
    /// 或白名单绝对地址（https://auth.muse.ai/* 等），这些请求若不改写会命中启动器根路径
    /// 或直接逃到真实域名（Cookie 落浏览器、服务端会话接不上）；这里统一改写到本账号前缀下。
    /// 服务端另有基于 Referer 的兜底路由，覆盖无法拦截的请求（动态 script/link/img 等）。
    /// </summary>
    public static string BuildRoutingBridgeScript(long accountId, string currentHost, string intendedPath = "/")
    {
        var accountPrefix = UpstreamProxy.AccountPrefix(accountId);
        var currentPrefix = UpstreamProxy.PrefixForHost(accountId, currentHost);
        var script = BridgeScriptTemplate
            .Replace("__ACCOUNT_PREFIX__", JsonSerializer.Serialize(accountPrefix))
            .Replace("__CURRENT_PREFIX__", JsonSerializer.Serialize(currentPrefix))
            .Replace("__CURRENT_HOST__", JsonSerializer.Serialize(currentHost.ToLowerInvariant()))
            .Replace("__INTENDED_PATH__", JsonSerializer.Serialize(string.IsNullOrEmpty(intendedPath) ? "/" : intendedPath));
        return script;
    }

    private const string BridgeScriptTemplate = """
(function(){try{
var P=__ACCOUNT_PREFIX__,CP=__CURRENT_PREFIX__,CH=__CURRENT_HOST__,WANT=__INTENDED_PATH__;
var nativeReplaceState=history.replaceState.bind(history);
var nativePushState=history.pushState.bind(history);
window.__museNativeReplaceState=nativeReplaceState;
window.__museNativePushState=nativePushState;
/* Next App Router 按 location.pathname 匹配路由，/muse/{id}/ 会被当未知路由显示
   「找不到页面」。桥在 <head> 最前面、Next 脚本加载前先把地址规范化为真实路径，
   页面稳定后再由路由修复脚本恢复代理前缀；popstate（前进/后退）时同样先剥前缀，
   让 Next 的 popstate 处理读到真实路径。仅主站页面需要，认证域名页面不做。 */
function stripPrefix(path){
  if(path===P)return '/';
  if(path.indexOf(P+'/')===0)return path.slice(P.length)||'/';
  return null;
}
if(CP===P){
  try{
    var stripped=stripPrefix(location.pathname);
    if(stripped!==null&&stripped!==location.pathname)
      nativeReplaceState(history.state,'',(WANT||stripped)+location.search+location.hash);
  }catch(e){}
  window.addEventListener('popstate',function(){try{
    var s=stripPrefix(location.pathname);
    if(s!==null&&s!==location.pathname)
      nativeReplaceState(history.state,'',s+location.search+location.hash);
  }catch(e){}},true);
}
var SUF=['muse.ai','meta.ai','meta.com','facebook.com','facebook.net','fbcdn.net','instagram.com','cdninstagram.com','metaaiusercontent.com','ecto1usercontent.com','metaaivm.com'];
var EXACT=['accounts.google.com','appleid.apple.com'];
var STATIC={'/':1,'/index.html':1,'/style.css':1,'/app.js':1,'/qrcode.min.js':1,'/favicon.ico':1};
function allowed(h){h=(h||'').toLowerCase();if(EXACT.indexOf(h)>=0)return true;
  for(var i=0;i<SUF.length;i++){if(h===SUF[i]||h.slice(-SUF[i].length-1)==='.'+SUF[i])return true;}return false;}
function prefixFor(h){return h==='muse.ai'?P:P+'/@/'+h;}
function mapPath(path){if(STATIC[path])return null;
  if(path===P||path.indexOf(P+'/')===0)return null;return CP+path;}
function fix(u){
  if(typeof u!=='string'||!u)return u;
  if(u===P||u.indexOf(P+'/')===0||u.indexOf(P+'?')===0)return u;
  try{
    if(u.slice(0,2)==='//'){var pu=new URL('https:'+u);
      return allowed(pu.hostname)?prefixFor(pu.hostname)+pu.pathname+pu.search+pu.hash:u;}
    if(/^https?:\/\//i.test(u)){var au=new URL(u);
      if(au.origin===location.origin){var mp=mapPath(au.pathname);
        return mp?mp+au.search+au.hash:u;}
      return allowed(au.hostname)?prefixFor(au.hostname)+au.pathname+au.search+au.hash:u;}
    if(u.charAt(0)==='/'){var rp=mapPath(u.split(/[?#]/)[0]);
      return rp?CP+u:u;}
  }catch(e){}
  return u;
}
function fixWs(u){
  try{var url=new URL(u,location.href);
    if(url.protocol==='ws:'||url.protocol==='wss:'){
      if(url.host===location.host)return u;
      if(!allowed(url.hostname))return u;
      return (location.protocol==='https:'?'wss://':'ws://')+location.host
        +prefixFor(url.hostname)+url.pathname+url.search;
    }
    var f=fix(url.href);
    if(f!==url.href)return (location.protocol==='https:'?'wss://':'ws://')+location.host+f;
  }catch(e){}
  return u;
}
/* checkpoint 诊断（第 1 期）：新账号首登触发邮箱验证码时，上游只回 403 +
   checkpointRequired、未必给验证页地址。fetch 与 XHR 都要检测，并把脱敏诊断
   发给父页面记入 /api/diag/logs：只记请求 host/path、状态码、响应 JSON 字段名、
   URL 类字段的 host/path（长段疑似令牌打码），绝不记 query/token/验证码/字段值。 */
function redactPath(path){return String(path||'/').split('/').map(function(seg){
  return seg.length>=16?':redacted':seg;}).join('/');}
function safeHostPath(u){try{
  var url=new URL(String(u),location.href),path=url.pathname;
  if(path.indexOf(P+'/@/')===0){var rest=path.slice(P.length+3),slash=rest.indexOf('/');
    return slash<0?rest+'/':rest.slice(0,slash)+redactPath(rest.slice(slash));}
  if(path===P||path.indexOf(P+'/')===0)
    return CH+redactPath(path.slice(P.length)||'/');
  if(url.origin!==location.origin)return url.hostname+redactPath(path);
  return CH+redactPath(path);
}catch(e){return CH+'/';}}
var lastCheckpointKey='',lastCheckpointAt=0;
function reportCheckpoint(via,reqUrl,status,text){try{
  if(!text||text.indexOf('checkpointRequired')<0)return;
  if(window.parent===window)return;
  var fields=[],urls=[];
  try{var obj=JSON.parse(text);
    (function walk(v,prefix,depth){
      if(depth>4||fields.length>=50||!v||typeof v!=='object')return;
      Object.keys(v).forEach(function(k){
        if(fields.length>=50)return;
        var p=prefix?prefix+'.'+k:k;fields.push(p);
        var val=v[k];
        if(typeof val==='string'&&urls.length<20
          &&/(checkpoint|redirect|next|continue|return|url|href|location)/i.test(k)
          &&(/^[a-z][a-z0-9+.-]*:\/\//i.test(val)||val.charAt(0)==='/'))
          urls.push(p+'='+safeHostPath(val));
        else walk(val,p,depth+1);
      });
    })(obj,'',0);
  }catch(e){fields=['<non-json>'];}
  var diag={via:via,status:status||0,request:safeHostPath(reqUrl),
    account:(P.match(/\/muse\/(\d+)/)||[])[1]||'',
    fields:fields,urls:urls,hasUrl:urls.length>0};
  var key=via+'|'+diag.request+'|'+fields.join(',');
  var now=Date.now();
  if(key===lastCheckpointKey&&now-lastCheckpointAt<5000)return;
  lastCheckpointKey=key;lastCheckpointAt=now;
  window.parent.postMessage({__musel:'checkpoint',diag:diag},'*');
}catch(e){}}
var of=window.fetch;
if(typeof of==='function'){window.fetch=function(input,init){try{
  if(typeof input==='string')input=fix(input);
  else if(typeof URL!=='undefined'&&input instanceof URL){
    var f=fix(input.href);if(f!==input.href)input=new URL(f,location.href);}
  else if(typeof Request!=='undefined'&&input instanceof Request){
    var rf=fix(input.url);
    if(rf!==input.url)input=new Request(new URL(rf,location.href).href,input);}
}catch(e){}var reqUrl=typeof input==='string'?input:(input&&input.url?input.url:String(input||''));
  var pr=of.call(this,input,init);
  pr.then(function(r){try{if(r&&r.status===403){r.clone().text().then(function(tx){
    reportCheckpoint('fetch',reqUrl,r.status,tx);
  }).catch(function(){});}}catch(e){}});
  return pr;};}
if(window.XMLHttpRequest){var xo=XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open=function(){try{
    if(arguments.length>1){arguments[1]=fix(String(arguments[1]));
      this.__muselUrl=String(arguments[1]);}
    if(typeof this.addEventListener==='function'&&!this.__muselCheckpointHook){
      this.__muselCheckpointHook=true;var xhr=this;
      xhr.addEventListener('loadend',function(){try{
        if(xhr.status!==403)return;
        var tx='';
        if(!xhr.responseType||xhr.responseType==='text')tx=xhr.responseText||'';
        else if(xhr.responseType==='json'&&xhr.response)
          tx=typeof xhr.response==='string'?xhr.response:JSON.stringify(xhr.response);
        reportCheckpoint('xhr',xhr.__muselUrl||'',xhr.status,tx);
      }catch(e){}});
    }}catch(e){}
    return xo.apply(this,arguments);};}
if(navigator.sendBeacon){var sb=navigator.sendBeacon.bind(navigator);
  navigator.sendBeacon=function(u,d){try{u=fix(typeof u==='string'?u:(u&&u.href?u.href:u));}catch(e){}
    return sb(u,d);};}
if(window.EventSource){var OE=window.EventSource;
  var NE=function(u,c){try{u=fix(String(u));}catch(e){}return new OE(u,c);};
  NE.prototype=OE.prototype;NE.CONNECTING=OE.CONNECTING;NE.OPEN=OE.OPEN;NE.CLOSED=OE.CLOSED;
  window.EventSource=NE;}
if(window.WebSocket){var OW=window.WebSocket;
  var NW=function(u,protocols){var orig=String(u);try{u=fixWs(orig);}catch(e){}
    var ws=protocols!==undefined?new OW(u,protocols):new OW(u);
    try{var oh='';try{var ou=new URL(orig);oh=ou.host+ou.pathname;}catch(e2){}
      var diag=function(ev,code){try{window.parent.postMessage({__musel:'ws-diag',event:ev,host:oh,code:code||0},'*');}catch(e3){}};
      ws.addEventListener('error',function(){diag('error',0);});
      ws.addEventListener('close',function(e){if(e.code!==1000&&e.code!==1001)diag('close',e.code);});
    }catch(e){}
    return ws;};
  NW.prototype=OW.prototype;
  NW.CONNECTING=OW.CONNECTING;NW.OPEN=OW.OPEN;NW.CLOSING=OW.CLOSING;NW.CLOSED=OW.CLOSED;
  window.WebSocket=NW;}
if(window.Worker){var OWorker=window.Worker;
  window.Worker=function(u,o){try{u=fix(typeof u==='string'?u:u.href);}catch(e){}
    return new OWorker(u,o);};}
if(navigator.serviceWorker&&navigator.serviceWorker.register){
  var swr=navigator.serviceWorker.register.bind(navigator.serviceWorker);
  navigator.serviceWorker.register=function(u,o){try{
    u=fix(typeof u==='string'?u:u.href);
    if(o&&typeof o.scope==='string')o=Object.assign({},o,{scope:fix(o.scope)});
  }catch(e){}return swr(u,o);};}
if(window.history){
  var ps=nativePushState;
  history.pushState=function(){var a=Array.prototype.slice.call(arguments);
    try{if(a.length>2&&typeof a[2]==='string')a[2]=fix(a[2]);}catch(e){}
    return ps.apply(this,a);};
  var rs=nativeReplaceState;
  history.replaceState=function(){var a=Array.prototype.slice.call(arguments);
    try{if(a.length>2&&typeof a[2]==='string')a[2]=fix(a[2]);}catch(e){}
    return rs.apply(this,a);};
}
document.addEventListener('click',function(e){try{
  if(e.defaultPrevented||e.button!==0||e.metaKey||e.ctrlKey||e.shiftKey||e.altKey)return;
  var a=e.target&&e.target.closest?e.target.closest('a[href]'):null;
  if(!a||a.hasAttribute('download'))return;
  var target0=a.getAttribute('target');
  var hrefUrl=null;try{hrefUrl=new URL(a.href);}catch(e){}
  /* 主站站内链接交给 Next 做 SPA 导航（history 补丁会把地址写回代理前缀）；
     整页跳转到代理前缀正是 404 的来源。只有跨域认证链接和新窗口才拦截。 */
  if(CP===P&&hrefUrl&&hrefUrl.origin===location.origin&&(!target0||target0==='_self'))return;
  var f=fix(a.href);
  if(f===a.href)return;
  e.preventDefault();
  var target=a.getAttribute('target');
  /* 主站站内链接（如安全输入卡 /connect/...）即使 target=_blank 也在当前 iframe 内打开，
     不跳新标签页；只有真正的外部站点才开新窗口。 */
  var sameSite=hrefUrl&&(hrefUrl.hostname==='muse.ai'||hrefUrl.hostname.endsWith('.muse.ai'));
  if(target&&target!=='_self'&&!sameSite)window.open(f,target);
  else location.href=f;
}catch(err){}},true);
document.addEventListener('submit',function(e){try{
  var form=e.target;if(!form||!form.action)return;
  var submitter=e.submitter;
  if(submitter&&submitter.formAction){var sf=fix(submitter.formAction);
    if(sf!==submitter.formAction)submitter.formAction=new URL(sf,location.href).href;}
  var f=fix(form.action);
  if(f!==form.action)form.action=new URL(f,location.href).href;
}catch(err){}},true);
var oo=window.open;
if(typeof oo==='function'){window.open=function(u){try{
  if(typeof u==='string'&&u){var f=fix(u);
    var hu=null;try{hu=new URL(u,location.href);}catch(e2){}
    if(hu&&(hu.hostname==='muse.ai'||hu.hostname.endsWith('.muse.ai'))){
      location.href=new URL(f,location.href).href;return window;}
    if(f!==u)arguments[0]=new URL(f,location.href).href;}
}catch(e){}return oo.apply(window,arguments);};}
/* 登录弹窗/内嵌认证框的 postMessage：真实流程里认证页以 https://auth.muse.ai 等来源
   给主站发消息，主站校验 event.origin。代理后两边都是启动器同源，这里把来源翻译回去：
   发送方包装消息并标注真实页面源，接收方拦截后以正确 origin 重新派发。 */
function wrapPostMessage(win){try{
  if(!win||win.__museProxyPmWrapped)return;
  var orig=win.postMessage.bind(win);
  win.postMessage=function(data,targetOrigin,transfer){
    try{
      var to=typeof targetOrigin==='string'?targetOrigin
        :(targetOrigin&&targetOrigin.targetOrigin)||'*';
      var host='';try{host=new URL(to).hostname;}catch(e){}
      if(to==='*'||allowed(host)){
        return orig({__museProxyOrigin:'https://'+CH,data:data},location.origin,transfer);
      }
    }catch(e){}
    return orig(data,targetOrigin,transfer);
  };
  win.__museProxyPmWrapped=true;
}catch(e){}}
function isProxyPage(win){try{var pn=win.location.pathname;
  if(pn===P||pn.indexOf(P+'/')===0)return true;
  return !!(win.document&&win.document.querySelector('script[data-muse-web-bridge]'));
}catch(e){return false;}}
try{if(window.opener&&window.opener!==window&&isProxyPage(window.opener))
  wrapPostMessage(window.opener);}catch(e){}
try{if(window.parent&&window.parent!==window&&isProxyPage(window.parent))
  wrapPostMessage(window.parent);}catch(e){}
window.addEventListener('message',function(e){try{
  if(e.origin!==location.origin)return;
  var d=e.data;
  if(!d||typeof d!=='object'||!d.__museProxyOrigin)return;
  e.stopImmediatePropagation();
  window.dispatchEvent(new MessageEvent('message',{
    data:d.data,origin:d.__museProxyOrigin,source:e.source,ports:e.ports}));
}catch(err){}},true);
}catch(e){}})();
""";

    public static string BuildInjectionScripts(InjectSettings s)
    {
        var sb = new StringBuilder();
        if (s.DarkTheme.HasValue)
            sb.AppendLine(ThemeHelper.BuildDomThemeSyncScript(s.DarkTheme.Value));
        if (s.AutoApproveLevel > AutoApproveHelper.LevelOff)
            sb.AppendLine(AutoApproveHelper.BuildSyncScript(s.AutoApproveLevel));
        if (s.TaskProbeEnabled)
            sb.AppendLine(TaskProbeHelper.BuildSyncScript(true));
        return sb.ToString();
    }
}

public sealed record InjectSettings(
    bool? DarkTheme,
    int AutoApproveLevel,
    bool TaskProbeEnabled);
