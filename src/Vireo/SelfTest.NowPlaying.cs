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

    /// <summary>The Apps popup's Now playing card shows what the page plays: its picture with the site's icon, the title and
    /// artist, previous dimmed where the page has none, next pressed on the page itself, pause and play.</summary>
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
        try
        {
            Check("a call's and a game's sound play in tabs before it", await WaitFor(() => call.IsPlayingAudio && game.IsPlayingAudio, 8000),
                $"call {call.IsPlayingAudio} ({callSaid}, {await GestureEval(call, "document.querySelector('audio')?.paused+' '+document.querySelector('audio')?.currentTime")}), game {game.IsPlayingAudio} ({gameSaid})");
            var started = await GestureEval(tab, NowPlayingPage, awaitPromise: true);
            await WaitFor(() => tab.IsPlayingAudio, 8000);
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing && PrismWidget.PageReadyForTest, 20000);
            const string Card = """
                (() => {
                  const np = document.querySelector('.isl .np'), isl = document.querySelector('.isl'); if (!np || np.hidden || !isl || isl.hidden) return 'hidden';
                  const q = (s) => np.querySelector(s);
                  return [q('.np-n').textContent, q('.np-a').textContent, q('.np-site').textContent, q('.np-art').classList.contains('plain') ? 'plain' : q('.np-pic').naturalWidth > 0 ? 'picture' : 'picture not loaded',
                    q('.np-prev').disabled ? 'prev off' : 'prev on', q('.np-next').disabled ? 'next off' : 'next on', q('.np-pp').title,
                    q('.np-bar').hidden ? 'no line' : 'line', q('.np-eq').hidden ? 'still' : 'bars'].join(' | ');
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
            Check("Now playing shows the page's own title, artist and picture", shown.Contains("Test song for the card | Test artist") && shown.Contains("| picture |"), $"{shown} ({started})");
            Check("with previous dimmed (the page has none) and next on", shown.Contains("prev off") && shown.Contains("next on"), shown);
            Check("with where it is and the moving bars while it plays", shown.Contains("| line |") && shown.Contains("bars") && shown.Contains("Pause"), shown);
            // The Island: a pill with the title; resting the pointer on it opens the card in place (not passing over); leaving
            // or Escape closes it.
            var pill = (await AppsEval("(() => { const i = document.querySelector('.isl'); return i ? [i.querySelector('.pt').textContent, i.classList.contains('on') ? 'open' : 'closed', getComputedStyle(i.querySelector('.np')).display].join(' | ') : 'none'; })()")).Trim('"');
            Check("the Island rests as a pill with the title and artist", pill.StartsWith("Test song for the card \u00b7 Test artist") && pill.Contains("closed") && !pill.EndsWith("none"), pill);
            await AppsEval("(() => { const i = document.querySelector('.isl'); i.dispatchEvent(new PointerEvent('pointerenter')); i.dispatchEvent(new PointerEvent('pointerleave')); return ''; })()");
            await Task.Delay(400);
            Check("passing over it does not open it", (await AppsEval("document.querySelector('.isl').classList.contains('on') ? 'open' : 'closed'")).Trim('"') == "closed");
            await AppsEval("(() => { document.querySelector('.isl').dispatchEvent(new PointerEvent('pointerenter')); return ''; })()");
            await Task.Delay(450);
            var open = (await AppsEval("(() => { const i = document.querySelector('.isl'), n = i.querySelector('.np'), r = n.getBoundingClientRect(); return (i.classList.contains('on') ? 'open' : 'closed') + ' ' + Math.round(r.height) + ' ' + getComputedStyle(n).opacity; })()")).Trim('"');
            Check("resting on it opens the card in place", open.StartsWith("open 148") && open.EndsWith(" 1"), open);
            await AppsShot("98-apps-island-open");
            await AppsEval("(() => { document.querySelector('.isl').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); return ''; })()");
            await Task.Delay(100);
            Check("Escape closes it", (await AppsEval("document.querySelector('.isl').classList.contains('on') ? 'open' : 'closed'")).Trim('"') == "closed");
            await Task.Delay(1200);
            await AppsShot("98-apps-now-playing");

            await AppsEval("document.querySelector('.np-next').click()");
            var pressed = "";
            for (var t = 0; t < 4000 && !pressed.Contains("\"value\":1"); t += 200) { await Task.Delay(200); pressed = await GestureEval(tab, "window.__next"); }
            Check("next is pressed on the page itself", pressed.Contains("\"value\":1"), pressed);

            // Clicking the card brings what plays in front: here its browser tab, chosen again after another one was.
            var chip = await AppsEval("document.querySelector('.np-where span').textContent");
            Check("the card says where it plays", chip.Contains("This tab"), chip);
            await browser.ActivateAsync(call);
            await WaitFor(() => browser.Active == call, 3000);
            await AppsEval("document.querySelector('.np-meta').click()");
            Check("clicking the card shows its tab in the browser", await WaitFor(() => browser.Active == tab, 4000), browser.Active?.Title ?? "none");
            PrismWidget.ShowWidget();
            await WaitFor(() => PrismWidget.IsShowing, 4000);

            await AppsEval("document.querySelector('.np-pp').click()");
            shown = await CardUntil(s => s.Contains("| Play |"), 6000);
            var source = await AppsEval("document.querySelector('.np-src').textContent");
            Check("pause from the card: it says Paused, the bars stop", shown.Contains("| Play |") && shown.Contains("still") && source.Contains("Paused"), $"{shown} / {source}");
            await Task.Delay(600);
            await AppsShot("98b-apps-now-playing-paused");

            await browser.CloseTabAsync(tab);
            shown = await CardUntil(s => s.Contains("hidden"), 8000);
            Check("with only a call's and a game's sound left, Now playing shows nothing", shown.Contains("hidden") && call.IsPlayingAudio && game.IsPlayingAudio, shown);
        }
        finally
        {
            foreach (var t in new[] { tab, call, game }) if (browser.AllTabs.Contains(t)) await browser.CloseTabAsync(t);
        }
    }
}
