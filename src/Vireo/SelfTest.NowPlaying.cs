using Vireo.Controls;

namespace Vireo;

internal sealed partial class SelfTest
{
    // A quiet tone in an <audio> (a made-up 30 s WAV), with what a music site tells the system: title, artist, a picture,
    // and a "next" button (no "previous").
    private const string NowPlayingPage =
        "(async()=>{const rate=8000,n=rate*30,b=new ArrayBuffer(44+n*2),v=new DataView(b);" +
        "const w=(o,s)=>[...s].forEach((c,i)=>v.setUint8(o+i,c.charCodeAt(0)));" +
        "w(0,'RIFF');v.setUint32(4,36+n*2,true);w(8,'WAVEfmt ');v.setUint32(16,16,true);v.setUint16(20,1,true);v.setUint16(22,1,true);" +
        "v.setUint32(24,rate,true);v.setUint32(28,rate*2,true);v.setUint16(32,2,true);v.setUint16(34,16,true);w(36,'data');v.setUint32(40,n*2,true);" +
        "for(let i=0;i<n;i++)v.setInt16(44+i*2,Math.sin(i/rate*2*Math.PI*440)*300,true);" +
        "const a=new Audio(URL.createObjectURL(new Blob([b],{type:'audio/wav'})));a.volume=.05;a.loop=true;document.body.append(a);window.__a=a;" +
        "const art='data:image/svg+xml,'+encodeURIComponent(\"<svg xmlns='http://www.w3.org/2000/svg' width='96' height='96'><defs><linearGradient id='g' x2='1' y2='1'><stop offset='0' stop-color='#0d6e4a'/><stop offset='.5' stop-color='#13a36c'/><stop offset='1' stop-color='#0b3b2a'/></linearGradient></defs><rect width='96' height='96' fill='url(#g)'/></svg>\");" +
        "navigator.mediaSession.metadata=new MediaMetadata({title:'Test song for the card',artist:'Test artist',artwork:[{src:art,sizes:'96x96',type:'image/svg+xml'}]});" +
        "window.__next=0;navigator.mediaSession.setActionHandler('nexttrack',()=>{window.__next++});" +
        "await a.play();return 'playing'})()";

    // A call: the other people's voices come as a live stream played by an <audio> (here a quiet tone made on the page).
    private const string CallSound =
        "(()=>{const c=new AudioContext(),o=c.createOscillator(),g=c.createGain(),d=c.createMediaStreamDestination();g.gain.value=.02;" +
        "o.connect(g);g.connect(d);o.start();const a=new Audio();a.srcObject=d.stream;document.body.append(a);a.play().catch(()=>{});return 'call'})()";

    // A game: sound made with Web Audio only, no video or audio of its own.
    private const string GameSound =
        "(async()=>{const c=new AudioContext(),o=c.createOscillator(),g=c.createGain();g.gain.value=.02;o.connect(g);g.connect(c.destination);" +
        "o.start();c.resume().catch(()=>{});return 'game'})()";

    /// <summary>
    /// Now playing in Apps (Black island, as an Island, by default): the Island's pill with the title and bars that follow Vireo's own sound; resting on it
    /// opens the glass player in place; the page's title and picture, previous dimmed where the page has none, next pressed on
    /// the page itself, seeking, mute, pause and play; clicking it shows the tab; the Always open version; the setting in
    /// Settings and in Apps' options.
    /// </summary>
    private async Task RunAppsNowPlayingAsync(MainWindow browser)
    {
        // Playing before it, in tabs further left: a call's sound (a live stream, as calls play the other people) and a game's
        // (Web Audio only). Now playing passes over both.
        // Each starts while its own tab is in front (a tab never shown may hold its media back).
        var call = await browser.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !call.IsLoading && call.Title.Length > 0);
        var callSaid = await GestureEval(call, CallSound);
        var game = await browser.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !game.IsLoading && game.Title.Length > 0);
        var gameSaid = await GestureEval(game, GameSound);
        var tab = await browser.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !tab.IsLoading && tab.Title.Length > 0);
        var lookBefore = MainWindow.AppsNowPlaying;
        var styleAtStart = MainWindow.AppsNowPlayingStyle;
        // A new profile starts with Black island, as an Island (his pick).
        Check("Now playing starts as Black island, as an Island", styleAtStart == "A" && lookBefore == "island", $"{styleAtStart} {lookBefore}");
        try
        {
            // The steps below press the Glass player's own buttons, so they use Glass.
            MainWindow.AppsNowPlayingStyle = "F";
            MainWindow.AppsNowPlaying = "island";
            Check("a call's and a game's sound play in tabs before it", await WaitFor(() => call.IsPlayingAudio && game.IsPlayingAudio, 8000),
                $"call {call.IsPlayingAudio} ({callSaid}, {await GestureEval(call, "document.querySelector('audio')?.paused+' '+document.querySelector('audio')?.currentTime")}), game {game.IsPlayingAudio} ({gameSaid})");
            var started = await GestureEval(tab, NowPlayingPage, awaitPromise: true);
            await WaitFor(() => tab.IsPlayingAudio, 8000);
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            const string Card = """
                (() => {
                  const b = document.getElementById('npx'); if (!b || b.hidden) return 'hidden';
                  const q = (s) => b.querySelector(s);
                  return [q('.npx-ttl').textContent, q('.npx-pic').getAttribute('src') ? (q('.npx-pic').naturalWidth > 0 ? 'picture' : 'picture not loaded') : 'plain',
                    q('.p').disabled ? 'prev off' : 'prev on', q('.n').disabled ? 'next off' : 'next on', q('.pp').title,
                    b.classList.contains('nodur') ? 'no line' : 'line', b.classList.contains('muted') ? 'muted' : 'sound', q('.npx-times').textContent].join(' | ');
                })()
                """;
            // Waits (asking without holding the window, which answers) until the card says what is wanted.
            async Task<string> CardUntil(Func<string, bool> done, int ms)
            {
                var said = "";
                for (var t = 0; t < ms; t += 200) { said = await AppsEval(Card); if (done(said)) break; await Task.Delay(200); }
                return said;
            }
            var shown = await CardUntil(s => s.Contains("Test song"), 8000);
            Check("Now playing shows the page's own title and picture", shown.Contains("Test song for the card |") && shown.Contains("| picture |"), $"{shown} ({started})");
            Check("with previous dimmed (the page has none) and next on", shown.Contains("prev off") && shown.Contains("next on"), shown);
            Check("with the seek line and the times while it plays", shown.Contains("| line |") && shown.Contains("Pause") && shown.Contains("-0:"), shown);

            // The Island: a glass pill with the title; resting the pointer on it opens the player in place (not passing over);
            // leaving or Escape closes it.
            var pill = (await AppsEval("(() => { const b = document.getElementById('npx'), p = b.querySelector('.npx-pill'); return [p.querySelector('.pt').textContent, b.classList.contains('on') ? 'open' : 'closed', Math.round(p.getBoundingClientRect().height), getComputedStyle(b.querySelector('.npx-card')).opacity].join(' | '); })()")).Trim('"');
            Check("the Island rests as a pill with the title", pill.StartsWith("Test song for the card | closed | 38 | 0"), pill);
            // The bars: Vireo's own sound, measured (the page plays a 440 Hz tone: the band holding 440 Hz is the loudest).
            {
                // Measured in the page itself (no microphone, nothing recorded): the tone's band is the loudest.
                var before = PrismWidget.LevelsPosted;
                var heard = await WaitFor(() => PrismWidget.LevelsPosted > before + 20 && PrismWidget.LastLevels is { } l && l.Max() > -90, 6000);
                var levels = PrismWidget.LastLevels ?? [];
                var tone = Enumerable.Range(0, Services.SoundBands.Count).First(b => Services.SoundBands.Edge(b + 1) > 440);
                var loudest = levels.Length == 0 ? -1 : Array.IndexOf(levels, levels.Max());
                Check("the Island's bars follow what plays, measured in its page (no microphone)", heard && Math.Abs(loudest - tone) <= 1 && PrismWidget.LevelsSource == "page",
                    $"{PrismWidget.LevelsPosted - before} levels, loudest band {loudest} (the tone's {tone}), from {PrismWidget.LevelsSource}{(PrismWidget.MeterProblem is { } p ? ", mixer: " + p : "")}");
            }
            // A page that cannot measure (its sound protected, or not allowed to start its own): the volume mixer's meter
            // moves the bars instead (also no recording).
            {
                PrismWidget.PageLevelsOffForTest = true;
                try
                {
                    var before = PrismWidget.LevelsPosted;
                    var heard = await WaitFor(() => PrismWidget.LevelsSource == "mixer" && PrismWidget.LevelsPosted > before + 20 && PrismWidget.LastLevels is { } l && l.Max() > -80, 9000);
                    Check("when the page cannot measure, the volume mixer's meter moves the bars", heard,
                        $"{PrismWidget.LevelsPosted - before} levels, loudest {(PrismWidget.LastLevels is { Length: > 0 } l2 ? l2.Max() : -120):0} dB, from {PrismWidget.LevelsSource}{(PrismWidget.MeterProblem is { } p ? ", mixer: " + p : "")}");
                }
                finally { PrismWidget.PageLevelsOffForTest = false; }
            }
            await AppsShot("98-apps-island");

            await AppsEval("(() => { const b = document.getElementById('npx'); b.dispatchEvent(new PointerEvent('pointerenter')); b.dispatchEvent(new PointerEvent('pointerleave')); return ''; })()");
            await Task.Delay(400);
            Check("passing over it does not open it", (await AppsEval("document.getElementById('npx').classList.contains('on') ? 'open' : 'closed'")).Trim('"') == "closed");
            await AppsEval("(() => { document.getElementById('npx').dispatchEvent(new PointerEvent('pointerenter')); return ''; })()");
            await Task.Delay(800);
            var open = (await AppsEval("(() => { const b = document.getElementById('npx'), c = b.querySelector('.npx-card'), r = c.getBoundingClientRect(); return (b.classList.contains('on') ? 'open' : 'closed') + ' ' + Math.round(r.height) + ' ' + getComputedStyle(c).opacity + ' ' + (innerHeight >= Math.round(r.bottom) ? 'fits' : 'cut off'); })()")).Trim('"');
            Check("resting on it opens the glass player in place, inside the window", open == "open 238 1 fits", open);
            await AppsShot("98-apps-island-open");

            // Seeking: pressing halfway along the line moves the page there (a 30 s song: to about 15 s).
            await AppsEval("(() => { const bar = document.querySelector('.npx-bar'), r = bar.getBoundingClientRect(), o = { clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, button: 0, pointerId: 1, bubbles: true }; bar.dispatchEvent(new PointerEvent('pointerdown', o)); bar.dispatchEvent(new PointerEvent('pointerup', o)); return ''; })()");
            var at = 0.0;
            for (var t = 0; t < 3000 && !(at > 13 && at < 18); t += 200)
            {
                await Task.Delay(200);
                var said = System.Text.RegularExpressions.Regex.Match(await GestureEval(tab, "String(window.__a.currentTime)"), "\"value\":\"([0-9.]+)\"").Groups[1].Value;
                double.TryParse(said, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at);
            }
            Check("pressing halfway along the seek line moves the song there", at is > 13 and < 18, $"{at:0.0} s");

            await AppsEval("(() => { document.getElementById('npx').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); return ''; })()");
            await Task.Delay(100);
            Check("Escape closes it", (await AppsEval("document.getElementById('npx').classList.contains('on') ? 'open' : 'closed'")).Trim('"') == "closed");

            await AppsEval("document.querySelector('.npx-glass.n').click()");
            var pressed = "";
            for (var t = 0; t < 4000 && !pressed.Contains("\"value\":1"); t += 200) { await Task.Delay(200); pressed = await GestureEval(tab, "window.__next"); }
            Check("next is pressed on the page itself", pressed.Contains("\"value\":1"), pressed);

            // Right-click mutes the tab; the glass button where the original had its heart gives the sound back.
            await AppsEval("document.querySelector('.npx-card').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))");
            shown = await CardUntil(s => s.Contains("| muted |"), 4000);
            Check("right-click mutes it, and it says so", shown.Contains("| muted |") && tab.IsMuted, shown);
            await AppsEval("document.querySelector('.npx-mute').click()");
            shown = await CardUntil(s => s.Contains("| sound |"), 4000);
            Check("its sound button turns the sound back on", shown.Contains("| sound |") && !tab.IsMuted, shown);

            // Clicking the card brings what plays in front: here its browser tab, chosen again after another one was.
            await browser.ActivateAsync(call);
            await WaitFor(() => browser.Active == call, 3000);
            await AppsEval("document.querySelector('.npx-ttl').click()");
            Check("clicking the card shows its tab in the browser", await WaitFor(() => browser.Active == tab, 4000), browser.Active?.Title ?? "none");
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing, 4000);

            // Always open: no pill, the player above the apps, the apps below it (nothing covered).
            MainWindow.AppsNowPlaying = "open";
            await Task.Delay(900);
            var fixedLook = (await AppsEval("(() => { const b = document.getElementById('npx'), c = b.querySelector('.npx-card').getBoundingClientRect(), g = document.getElementById('wrap').getBoundingClientRect(); return [b.classList.contains('open-look') ? 'always open' : 'island', getComputedStyle(b.querySelector('.npx-pill')).display, Math.round(c.height), getComputedStyle(b.querySelector('.npx-card')).opacity, g.top >= c.bottom ? 'apps below' : 'apps covered'].join(' | '); })()")).Trim('"');
            Check("Always open: the player above the apps, no pill, nothing covered", fixedLook == "always open | none | 238 | 1 | apps below", fixedLook);
            await AppsShot("98c-apps-now-playing-open");
            // The same choice in Apps' options, showing the one in use.
            var option = (await AppsEval("(() => { const s = document.getElementById('segNp'); return s ? [...s.querySelectorAll('button')].map(b => b.textContent + (b.classList.contains('on') ? '*' : '')).join(' | ') : 'none'; })()")).Trim('"');
            Check("Apps' options offer Island and Always open (the one in use marked)", option == "Island | Always open*", option);
            await AppsEval("document.querySelector('#segNp button[data-v=\"island\"]').click()");
            Check("choosing Island there is Vireo's setting", await WaitFor(() => MainWindow.AppsNowPlaying == "island", 3000), MainWindow.AppsNowPlaying);

            await AppsEval("document.querySelector('.npx-glass.pp').click()");
            shown = await CardUntil(s => s.Contains("| Play |"), 6000);
            Check("pause from the player: its button says Play", shown.Contains("| Play |") && !tab.IsPlayingAudio, shown);
            await Task.Delay(600);
            await AppsShot("98b-apps-now-playing-paused");

            // Settings, Look: the same choice.
            browser.Settings.SettingsSection = "Look";
            await browser.ShowSettingsAsync();
            await WaitFor(() => browser.SettingsShowing, 6000);
            await Task.Delay(800);
            var page = (await browser.SettingsEvalAsync("document.body.innerText")).Trim('"');
            page += (await browser.SettingsEvalAsync("(() => { let t = ''; for (const b of document.querySelectorAll('.k-choice')) { b.click(); " +
                "t += [...document.querySelectorAll('.k-list .item .label')].map(l => l.textContent).join('|') + '|'; " +
                "document.body.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true })); } return t; })()")).Trim('"');
            Check("Settings, Look has Now playing in Apps: Island or Always open", page.Contains("Now playing in Apps") && page.Contains("Always open"), "");
            Check("and the player's style, each with what it is", page.Contains("Player style") && page.Contains("Blue glass") && page.Contains("Raised keys that press in"), "");
            var styleBefore = MainWindow.AppsNowPlayingStyle;
            await browser.SettingsEvalAsync("(() => { const b = [...document.querySelectorAll('.k-pick')].find(x => x.textContent.startsWith('Light')); b && b.click(); return !!b; })()");
            await Task.Delay(400);
            Check("picking Light there is the setting, and Apps follows", MainWindow.AppsNowPlayingStyle == "I"
                && (await AppsEval("document.getElementById('npx').classList.contains('s-I') ? 'I' : '?'")).Trim('"') == "I", MainWindow.AppsNowPlayingStyle);
            MainWindow.AppsNowPlayingStyle = styleBefore;
            await browser.CloseSettingsAsync();

            await browser.CloseTabAsync(tab);
            shown = await CardUntil(s => s.Contains("hidden"), 8000);
            Check("with only a call's and a game's sound left, Now playing shows nothing", shown.Contains("hidden") && call.IsPlayingAudio && game.IsPlayingAudio, shown);
        }
        finally
        {
            MainWindow.AppsNowPlaying = lookBefore;
            MainWindow.AppsNowPlayingStyle = styleAtStart;
            foreach (var t in new[] { tab, call, game }) if (browser.AllTabs.Contains(t)) await browser.CloseTabAsync(t);
        }
    }
}
