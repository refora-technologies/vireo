namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The whole Settings page, screen by screen, at a narrow window and the usual one, and a check that no button or label
    /// reaches past the card it sits in, or is cut short where it was not meant to be (cut with "..." on purpose is fine).
    /// </summary>
    private async Task RunSettingsLookStepsAsync()
    {
        foreach (var width in new[] { 1280, 860 })
        {
            w.Width = width;
            await Task.Delay(400);
            await w.ShowSettingsAsync();
            await WaitFor(() => w.SettingsShowing, 5000);
            await Task.Delay(500);
            await w.SettingsEvalAsync("scrollTo(0, 0)");
            for (var page = 0; page < 14; page++)
            {
                await Task.Delay(450); // the cards that came into view have flowed in
                await Shot($"60-settings-{width}-{page:00}");
                var end = await w.SettingsEvalAsync("scrollY >= document.documentElement.scrollHeight - innerHeight - 1");
                if (end == "true") break;
                await w.SettingsEvalAsync("scrollTo(0, scrollY + innerHeight * 0.85)");
            }
            // Anything drawn past the right edge of its card (or of the column) is cut off; text that needs more room than it has
            // and is neither wrapped nor shortened with "..." is cut too.
            var found = await w.SettingsEvalAsync("""
                (() => {
                  const out = [];
                  const col = document.getElementById('column').getBoundingClientRect();
                  for (const e of document.querySelectorAll('#column button, #column .k-text, #column .k-label, #column .k-hint, #column .st-short-name, #column .st-head')) {
                    if (!e.offsetParent) continue;
                    const r = e.getBoundingClientRect();
                    const card = e.closest('.k-card-row')?.getBoundingClientRect() ?? col;
                    const words = (e.textContent || '').trim().slice(0, 40);
                    if (r.right > card.right + 1) out.push(`'${words}' ends at ${Math.round(r.right)} of ${Math.round(card.right)}`);
                    const s = getComputedStyle(e);
                    if (s.whiteSpace === 'nowrap' && s.textOverflow !== 'ellipsis' && e.scrollWidth > e.clientWidth + 1.5)
                      out.push(`text '${words}' needs ${e.scrollWidth} px, has ${e.clientWidth}`);
                  }
                  return [...new Set(out)].slice(0, 8).join(' | ');
                })()
                """);
            var overflow = found.Trim('"');
            Check($"nothing in Settings is cut off at a {width} px window", overflow.Length == 0, overflow);
            await w.CloseSettingsAsync();
            await Task.Delay(400);
        }
        w.Width = 1280;
    }
}
