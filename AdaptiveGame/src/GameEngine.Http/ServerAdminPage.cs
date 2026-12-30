using System.Text;

namespace GameEngine.Http;

/// <summary>
/// Серверная панель наблюдаемости: воркеры и их очереди, матчи, переносы,
/// дамп/восстановление. Работает поверх /api/admin/* и не содержит игровой логики.
/// </summary>
internal static class ServerAdminPage
{
    private const string Css = """
        :root { --bg: #07101a; --card: #0d1828; --card2: #112036; --line: #233a58; --ink: #e6f0ff; --muted: #89a0c2; --mint: #5eead4; --amber: #fbbf24; --rose: #fb7185; }
        * { box-sizing: border-box; }
        body { margin: 0; background: linear-gradient(160deg, #0b1a2e 0%, var(--bg) 55%); color: var(--ink); font: 13px/1.45 "Segoe UI", system-ui, sans-serif; }
        header { display: flex; align-items: center; gap: 12px; padding: 12px 20px; border-bottom: 1px solid var(--line); background: rgba(7, 14, 24, .9); }
        header h1 { margin: 0; font-size: 16px; letter-spacing: .3px; }
        .dot { width: 10px; height: 10px; border-radius: 50%; background: var(--rose); box-shadow: 0 0 9px var(--rose); }
        .dot.on { background: var(--mint); box-shadow: 0 0 10px var(--mint); }
        header .sp { flex: 1; }
        header a { color: var(--mint); text-decoration: none; font-size: 12px; }
        main { padding: 16px 20px 24px; max-width: 1440px; margin: 0 auto; display: grid; gap: 12px; }
        .stats { display: grid; grid-template-columns: repeat(4, minmax(120px, 1fr)); gap: 10px; }
        .stat { background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 10px 12px; }
        .stat span { display: block; color: var(--muted); font-size: 10.5px; text-transform: uppercase; letter-spacing: .8px; }
        .stat b { font-size: 20px; color: var(--mint); }
        .card { background: var(--card); border: 1px solid var(--line); border-radius: 11px; padding: 12px 14px; }
        .card h2 { margin: 0 0 9px; font-size: 11px; text-transform: uppercase; letter-spacing: 1px; color: var(--muted); }
        .row { display: flex; flex-wrap: wrap; gap: 7px; align-items: center; }
        button { background: #172845; color: var(--ink); border: 1px solid #2c446e; border-radius: 7px; padding: 5px 10px; font-size: 11.5px; cursor: pointer; }
        button:hover { background: #1f355a; }
        button.primary { background: #0f6b63; border-color: #1aa99d; }
        button.danger { background: #632334; border-color: #94344b; }
        input, select { background: var(--bg); color: var(--ink); border: 1px solid var(--line); border-radius: 6px; padding: 5px 7px; font: 11.5px "Consolas", monospace; }
        table { width: 100%; border-collapse: collapse; font-size: 11.5px; }
        th { text-align: left; color: var(--muted); font-weight: 500; padding: 5px 6px; border-bottom: 1px solid var(--line); }
        td { padding: 5px 6px; border-bottom: 1px solid #172740; vertical-align: middle; }
        code { color: var(--amber); font-family: "Consolas", monospace; font-size: 11px; }
        .bar { height: 7px; background: #172740; border-radius: 99px; overflow: hidden; min-width: 80px; }
        .bar i { display: block; height: 100%; background: linear-gradient(90deg, #5eead4, #38bdf8); }
        .bar.hot i { background: linear-gradient(90deg, #fbbf24, #fb7185); }
        .pill { display: inline-block; padding: 1px 7px; border-radius: 99px; border: 1px solid var(--line); color: var(--muted); font-size: 10.5px; }
        .ok { color: var(--mint); } .warn { color: var(--amber); } .bad { color: var(--rose); }
        .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
        .feed { max-height: 150px; overflow: auto; font: 10.8px/1.5 "Consolas", monospace; color: #a9bcdf; }
        .feed .err { color: var(--rose); }
        .hint { color: var(--muted); font-size: 11px; }
        @media (max-width: 900px) { .stats, .grid2 { grid-template-columns: 1fr; } }
        """;

    private const string Script = """
        const $ = (id) => document.getElementById(id);
        const api = '/api/admin';
        const log = (text, ok) => { const line = document.createElement('div'); line.innerHTML = '<span class="' + (ok === false ? 'err' : 'ok') + '">•</span> ' + String(text).replace(/</g, '&lt;'); $('log').prepend(line); while ($('log').childElementCount > 60) $('log').lastElementChild.remove(); };
        const request = async (url, options) => { const response = await fetch(url, options); const raw = await response.text(); let data = {}; try { data = raw ? JSON.parse(raw) : {}; } catch (e) { data = { raw }; } if (!response.ok) throw new Error((data.error || data.status || response.status) + ' (' + response.status + ')'); return data; };
        const post = (url, body) => request(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
        const bar = (depth, cap) => { const pct = cap > 0 ? Math.max(0, Math.min(100, Math.round(depth * 100 / cap))) : 0; return '<div class="bar' + (pct > 75 ? ' hot' : '') + '" title="' + depth + '/' + cap + '"><i style="width:' + pct + '%"></i></div><span class="hint">' + depth + '/' + cap + '</span>'; };

        async function refresh() {
          try {
            const s = await request(api + '/state');
            $('stServer').textContent = s.serverState || '—';
            $('stWorkers').textContent = (s.workers || []).length;
            $('stMatches').textContent = (s.matches || []).length;
            $('stMigs').textContent = (s.migrations || []).length;
            $('stLamp').className = 'dot' + (s.serverState === 'Running' ? ' on' : '');
            renderWorkers(s.workers || []);
            renderMatches(s.matches || [], s.workers || []);
            renderMigrations(s.migrations || []);
          } catch (e) { $('stServer').textContent = 'ошибка'; log('state: ' + e.message, false); }
        }
        const renderWorkers = (workers) => {
          $('workersBody').innerHTML = workers.map(w => '<tr><td><code>#' + w.workerId + '</code></td><td>' + (w.currentGameId || '—') + '</td><td>' + bar(w.queueDepth || 0, w.queueCapacity || 0) + '</td><td>' + (w.queuePeakDepth || 0) + '</td><td>' + (w.queueEnqueued || 0) + ' / <span class="ok">' + (w.completedCycles || 0) + '</span></td><td>' + (w.queueRejected || 0) + '</td></tr>').join('') || '<tr><td colspan="6" class="hint">нет данных о воркерах</td></tr>';
        };
        const renderMatches = (matches, workers) => {
          const ids = workers.map(w => w.workerId);
          $('matchesBody').innerHTML = matches.map(m => {
            const options = ids.map(id => '<option value="' + id + '"' + (id === m.placement ? ' selected' : '') + '>#' + id + '</option>').join('');
            const stateTone = m.status === 'Running' ? 'ok' : (m.status === 'Stopped' || m.status === 'Failed' ? 'bad' : 'warn');
            return '<tr><td><code>' + m.id + '</code></td><td class="' + stateTone + '">' + (m.status || '—') + '</td><td><span class="pill">#' + m.placement + '</span></td><td>' + (m.tick || 0) + '</td><td>' + (m.queueCount || 0) + '</td><td>' + (m.autoTick ? 'ON' : 'off') + '</td><td><div class="row"><select id="mv-' + m.id + '">' + options + '</select><button onclick="migrate(\'' + m.id + '\')">Перенести</button><a class="hint" href="/arena?game=' + encodeURIComponent(m.id) + '">Арена →</a></div></td></tr>';
          }).join('') || '<tr><td colspan="7" class="hint">матчей нет</td></tr>';
        };
        const renderMigrations = (items) => {
          $('migrationsBody').innerHTML = items.map(m => '<tr><td><code>' + m.matchId + '</code></td><td>#' + m.fromWorker + ' → #' + m.toWorker + '</td><td>' + new Date(m.requestedAt).toLocaleTimeString() + '</td><td>' + new Date(m.completedAt).toLocaleTimeString() + '</td></tr>').join('') || '<tr><td colspan="4" class="hint">переносов ещё не было</td></tr>';
        };
        async function migrate(id) {
          const target = Number($('mv-' + id).value);
          try { await post(api + '/matches/' + encodeURIComponent(id) + '/migrate', { workerId: target }); log('перенос ' + id + ' → воркер #' + target + ' поставлен в очередь', true); refresh(); } catch (e) { log('перенос: ' + e.message, false); }
        }
        async function scale() {
          try { const result = await post(api + '/workers/scale', { count: Number($('scaleCount').value) }); log('пул воркеров: ' + result.workers, true); refresh(); } catch (e) { log('масштабирование: ' + e.message, false); }
        }
        async function dump() {
          try { const doc = await post(api + '/dump'); const blob = new Blob([JSON.stringify(doc, null, 2)], { type: 'application/json' }); const url = URL.createObjectURL(blob); const a = document.createElement('a'); a.href = url; a.download = 'adaptive-game-dump.json'; a.click(); URL.revokeObjectURL(url); log('дамп скачан: игр ' + (doc.games || []).length, true); } catch (e) { log('дамп: ' + e.message, false); }
        }
        async function restoreFile(input) {
          const file = input.files && input.files[0]; if (!file) return;
          try { const doc = JSON.parse(await file.text()); const result = await post(api + '/restore', doc); log('восстановлено: ' + result.restored + ', пропущено: ' + result.skipped, true); refresh(); } catch (e) { log('восстановление: ' + e.message, false); }
        }
        window.addEventListener('DOMContentLoaded', () => {
          $('btnScale').onclick = scale; $('btnDump').onclick = dump; $('btnRestore').onclick = () => $('restoreFile').click();
          $('restoreFile').onchange = (e) => restoreFile(e.target); refresh(); setInterval(refresh, 1000);
        });
        """;

    public static readonly string HtmlAdmin = Build();

    private static string Build()
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html lang='ru'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width, initial-scale=1'>");
        html.AppendLine("<title>AdaptiveGame — панель сервера</title><style>").Append(Css).AppendLine("</style></head><body>");
        html.AppendLine("""
            <header><span id="stLamp" class="dot"></span><h1>AdaptiveGame · панель сервера</h1><span class="sp"></span><a href="/arena">← к арене</a></header>
            <main>
              <div class="stats">
                <div class="stat"><span>состояние</span><b id="stServer">—</b></div>
                <div class="stat"><span>воркеры</span><b id="stWorkers">0</b></div>
                <div class="stat"><span>матчи</span><b id="stMatches">0</b></div>
                <div class="stat"><span>переносы</span><b id="stMigs">0</b></div>
              </div>
              <div class="card">
                <h2>Управление пулом и снимками</h2>
                <div class="row">
                  <input id="scaleCount" type="number" min="1" max="64" value="2" style="width:70px">
                  <button id="btnScale" class="primary">Применить число воркеров</button>
                  <button id="btnDump">Скачать дамп</button>
                  <button id="btnRestore">Восстановить из файла</button>
                  <input id="restoreFile" type="file" accept=".json" style="display:none">
                </div>
              </div>
              <div class="card"><h2>Воркеры и очереди</h2><table><thead><tr><th>воркер</th><th>текущий матч</th><th>очередь</th><th>пик</th><th>принято / циклов</th><th>отказов</th></tr></thead><tbody id="workersBody"></tbody></table></div>
              <div class="grid2">
                <div class="card"><h2>Матчи</h2><table><thead><tr><th>id</th><th>статус</th><th>воркер</th><th>тик</th><th>очередь</th><th>auto</th><th></th></tr></thead><tbody id="matchesBody"></tbody></table></div>
                <div class="card"><h2>Журнал переносов</h2><table><thead><tr><th>матч</th><th>маршрут</th><th>запрошен</th><th>завершён</th></tr></thead><tbody id="migrationsBody"></tbody></table></div>
              </div>
              <div class="card"><h2>Действия</h2><div id="log" class="feed"></div></div>
            </main>
            """);
        html.AppendLine("<script>").Append(Script).AppendLine("</script></body></html>");
        return html.ToString();
    }
}
