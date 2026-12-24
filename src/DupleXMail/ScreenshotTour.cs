using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DupleXMail;

/// <summary>"DupleXMail.exe --shots folder" walks the sample mailbox through every screen and saves pictures.</summary>
static class ScreenshotTour
{
    public static async Task RunAsync(MainForm form, WebView2 web, string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        async Task<string> Eval(string js) => await web.CoreWebView2.ExecuteScriptAsync(js);
        async Task Wait(string screen)
        {
            for (int i = 0; i < 300; i++) { if (await Eval("document.body.dataset.screen") == $"\"{screen}\"") return; await Task.Delay(50); }
            throw new TimeoutException($"TIMEOUT waiting for {screen}, on {await Eval("document.body.dataset.screen+' '+s.error+' '+s.busy")}");
        }
        async Task Shot(string name)
        {
            await Task.Delay(350);
            using (var f = File.Create(Path.Combine(dir, name + ".png"))) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
            File.WriteAllLines(Path.Combine(dir, "log.txt"), log);
            log.Add($"{name}: overflow-x={await Eval("document.documentElement.scrollWidth>innerWidth||document.getElementById('scroller').scrollWidth>document.getElementById('scroller').clientWidth")} page={await Eval("document.getElementById('scroller').scrollHeight+'/'+document.getElementById('scroller').clientHeight")} fonts={await Eval("[...document.fonts].filter(f=>f.status=='loaded').length")}");
        }
        Task Click(string id) => Eval($"document.getElementById('{id}').click()");
        try
        {
            await Eval($"window.__target={System.Text.Json.JsonSerializer.Serialize(Path.Combine(dir, "Mail backup"))}");
            await Wait("home"); await Shot("0-home-first"); await Click("topabout"); await Wait("about"); await Shot("0-about-from-home"); await Click("back"); await Wait("home"); await Click("export"); await Wait("signin"); await Shot("1-signin");
            await Click("about"); await Wait("about"); await Shot("2-about-version"); foreach (var t in new[] { "credits", "privacy", "legal" }) { await Click("tab-" + t); await Shot("2-about-" + t); } await Click("back");
            await Click("demo"); await Wait("choose"); await Shot("3-choose"); await Click("selectall"); await Shot("3-choose-all"); await Click("selectall"); log.Add("after clear all: " + await Eval("chosen().length")); await Eval("s.folders.forEach((f,i)=>{f.on=i<4});show('choose')");
            await Eval("document.getElementById('range').click()"); await Shot("4-choose-dates"); await Eval("document.getElementById('all').click()");
            await Click("next"); await Wait("destination"); await Shot("5-destination");
            await Click("tofiles"); await Wait("files");
            await Eval($"onHost({{type:'target',path:{System.Text.Json.JsonSerializer.Serialize(Path.Combine(dir, "Mail backup"))}}}); for(const f of ['mbox','eml','csv']) document.getElementById('f-'+f).click()");
            await Shot("6-files"); await Click("start"); await Wait("saving"); 
            for (int i = 0; i < 100 && await Eval("(s.view?.done||0)>40") != "true"; i++) await Task.Delay(50);
            await Shot("7-saving");
            async Task Docked(string to) { for (int i = 0; i < 60; i++) { if (await Eval("drawer.state().at==='" + to + "'&&!drawer.state().moving") == "true") return; await Task.Delay(50); } log.Add($"TIMEOUT drawer to '{to}': " + await Eval("JSON.stringify(drawer.state())")); }
            var size = form.Size; var where = form.Location;
            // Watches every frame while the drawer moves: the page above must hold still.
            await Eval("window.__y=[];window.__w=1;(function f(){if(!window.__w)return;const b=document.getElementById('pause')?.getBoundingClientRect(),g=document.querySelector('.foot')?.getBoundingClientRect();if(b)window.__y.push([Math.round(b.left),Math.round(b.top),Math.round(g.bottom)].join());requestAnimationFrame(f)})();1");
            await Click("toggle"); await Docked("below"); await Shot("7-below"); log.Add($"below: grew {form.Height - size.Height} tall, {form.Width - size.Width} wide");
            await Click("side"); await Docked("right"); await Shot("7-right"); log.Add((await Eval("(()=>{const f=document.getElementById('feed');return f.scrollHeight>f.clientHeight&&f.scrollHeight-f.scrollTop-f.clientHeight<40})()")) == "true" ? "feed still at its latest line" : "TIMEOUT feed lost its place"); log.Add($"right: grew {form.Height - size.Height} tall, {form.Width - size.Width} wide");
            await Click("side"); await Docked("below"); await Click("toggle"); await Docked("");
            log.Add("page positions while moving: " + await Eval("window.__w=0,[...new Set(window.__y)].join(' | ')"));
            log.Add($"window back to where it was: {form.Size == size && form.Location == where}");
            await Eval("s.account='firstname1@organization.example';show('saving')"); log.Add("address one line, whole: " + await Eval("(()=>{const w=document.getElementById('who');return [w.getClientRects().length,w.scrollWidth<=w.clientWidth].join()})()")); await Eval("s.account='sample@example.com';show('saving')");
            await Click("about"); await Wait("about"); log.Add("about while saving: " + await Eval("document.getElementById('back').textContent")); await Click("back");
            await Eval("window.__b=document.getElementById('pause');1"); await Task.Delay(1100); log.Add("pause button kept: " + await Eval("window.__b===document.getElementById('pause')"));
            log.Add("smallest text shown, px: " + await Eval("Math.min(...[...document.querySelectorAll('body *')].filter(e=>[...e.childNodes].some(n=>n.nodeType===3&&n.textContent.trim())&&e.offsetParent).map(e=>parseFloat(getComputedStyle(e).fontSize)))*0.85"));
            log.Add("ghost pages left behind: " + await Eval("document.querySelectorAll('.ghost').length"));
            await Eval("onHost({type:'blocked',subject:'Overdue invoice, open the attachment today',from:'Billing <billing@example.net>',folder:'Inbox/Projects',receivedUtc:'2026-03-04T15:00:00Z'});1"); await Shot("7-blocked");
            log.Add("popup open, skip focused: " + await Eval("[$('blocked').open,document.activeElement.id].join()")); await Click("b-skip"); log.Add("popup closed: " + await Eval("!$('blocked').open"));
            await Click("pause"); await Task.Delay(500); await Shot("8-paused"); await Click("pause");
            if (form.Source is Core.SampleMailSource fast) fast.DelayMs = 2;
            await Wait("done"); await Shot("9-done"); log.Add("drawer gone when done: " + await Eval("JSON.stringify(drawer.state().on)"));
            await Click("again"); await Wait("choose"); await Click("next"); await Wait("destination"); await Click("toaccount"); await Wait("account"); await Shot("11-account-gmail");
            Task Type(string id, string v) => Eval($"(()=>{{const e=document.getElementById('{id}');e.focus();e.value={System.Text.Json.JsonSerializer.Serialize(v)};e.dispatchEvent(new Event('input'))}})()");
            await Click("other"); await Type("a-user", "alex@example.org"); await Type("a-password", "wrong"); await Type("a-host", "127.0.0.1");
            var port = Environment.GetEnvironmentVariable("DXM_TEST_IMAP") ?? "1";
            await Type("a-port", port); await Click("test");
            for (int i = 0; i < 100 && await Eval("!!document.querySelector('.bad,.good')") != "true"; i++) await Task.Delay(100);
            await Shot("12-account-refused");
            if (port != "1")
            {
                await Type("a-password", "abcdabcdabcdabcd"); await Click("test");
                for (int i = 0; i < 100 && await Eval("!!document.querySelector('.good')") != "true"; i++) await Task.Delay(100);
                await Shot("13-account-ok");
                await Click("startcopy"); await Wait("saving");
                for (int i = 0; i < 100 && await Eval("(s.view?.done||0)>40") != "true"; i++) await Task.Delay(20);
                await Click("pause"); await Task.Delay(700); await Shot("14-copy-paused"); await Click("pause"); await Task.Delay(400); await Shot("15-copying");
                await Wait("done"); await Shot("16-copied");
                log.Add("copied: " + await Eval("JSON.stringify([s.result.saved,s.result.total,s.result.failures.length])") + " password left in page: " + await Eval("s.to_.password.length"));
                await Click("drop"); await Task.Delay(300); log.Add("password file after finishing: " + (Directory.GetFiles(AppPaths.Data, "target*.bin").Length > 0));
            }
            form.ClientSize = new Size(740, 700); await Shot("10-done-narrow");
            form.ClientSize = new Size(1280, 800); await Click("switch"); await Wait("signin");
            await Eval("onHost({type:'landing',to:'accounts',jobs:s.jobs,accounts:[{id:'1',name:'alex@example.com',lastUsed:'2026-12-20T15:00:00Z',unfinished:'Unfinished export'},{id:'2',name:'sam@example.org',lastUsed:null,unfinished:null}]});s.ready=true;show('accounts');1"); await Shot("17-accounts");
            await Click("gohome"); await Wait("home"); await Shot("18-home-jobs"); log.Add("jobs listed: " + await Eval("JSON.stringify(s.jobs.map(j=>[jobName(j),jobState(j)]))"));
            await Eval("document.getElementById('go-'+s.jobs.findIndex(j=>j.kind==='export')).click()"); await Wait("job"); await Shot("19-job"); await Click("back"); await Wait("home");
            // The PST made above goes back in through Import.
            await Click("import"); await Wait("source"); await Shot("20-import-source");
            await Click("back"); await Wait("home"); await Eval("document.getElementById('go-'+s.jobs.findIndex(j=>j.kind==='export')).click()"); await Wait("job"); await Click("importjob"); await Wait("choose");
            log.Add("export folder as import: " + await Eval("JSON.stringify([s.account,s.folders.map(f=>f.path+' '+f.count)])")); await Click("back"); await Wait("home");
            await form.OpenImportAsync(Directory.GetFiles(Path.Combine(dir, "Mail backup"), "*.pst", SearchOption.AllDirectories)[0]);
            await Wait("choose"); await Shot("20-import-choose"); await Click("next"); await Wait("account"); await Click("yahoo"); await Shot("21-import-yahoo");
            if (port != "1")
            {
                await Click("other"); await Type("a-user", "alex@example.com"); await Type("a-password", "abcdabcdabcdabcd"); await Type("a-host", "127.0.0.1"); await Type("a-port", port);
                await Click("startcopy"); await Wait("saving");
                for (int i = 0; i < 100 && await Eval("(s.view?.done||0)>40") != "true"; i++) await Task.Delay(20);
                await Click("pause"); for (int i = 0; i < 60 && await Eval("s.paused") != "true"; i++) await Task.Delay(50);
                await Shot("22-import-paused"); await Click("gohome"); await Wait("home"); await Shot("23-home-paused");
                log.Add("paused import listed first: " + await Eval("JSON.stringify([s.jobs[0].kind,s.jobs[0].paused,jobState(s.jobs[0])])"));
                await Click("go-0"); await Wait("done"); await Shot("24-imported");
                log.Add("imported: " + await Eval("JSON.stringify([s.result.saved,s.result.total,s.result.failures.length,s.result.notes.length])"));
                await Click("finish"); await Wait("home"); log.Add("home after import: " + await Eval("JSON.stringify(s.jobs.map(j=>[jobName(j),jobState(j)]))"));
                await Click("clearjobs"); for (int i = 0; i < 40 && await Eval("s.jobs.length") != "0"; i++) await Task.Delay(50);
                log.Add("jobs after clearing: " + await Eval("s.jobs.length") + ", export still on disk: " + (Directory.GetFiles(Path.Combine(dir, "Mail backup"), "*.pst", SearchOption.AllDirectories).Length > 0));
            }
        }
        catch (Exception e) { log.Add(e.ToString()); }
        File.WriteAllLines(Path.Combine(dir, "log.txt"), log);
        form.Close();
    }
}
