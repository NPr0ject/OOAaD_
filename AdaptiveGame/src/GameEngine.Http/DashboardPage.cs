using System.Text;

namespace GameEngine.Http;

/// <summary>
/// Визуализированный запуск: одностраничный дашборд над HTTP API движка.
/// Показывает состояние игры (лента статусов), очередь/тики, объекты и правила;
/// позволяет ставить команды, тикать, паузить/возобновлять, останавливать,
/// перезапускать и добавлять правила конструктором.
/// </summary>
internal static class DashboardPage
{
    private const string Style = """
        :root { color-scheme: dark; }
        * { box-sizing: border-box; }
        body { font-family: 'Segoe UI', system-ui, sans-serif; margin: 0; background: #0f1420; color: #e8ecf4; }
        header { padding: 18px 28px; background: #141b2d; border-bottom: 1px solid #26304a; display: flex; gap: 18px; align-items: baseline; }
        h1 { font-size: 20px; margin: 0; letter-spacing: .4px; }
        #gameId { color: #7fa7ff; font-size: 14px; }
        main { display: grid; grid-template-columns: 340px 1fr; gap: 18px; padding: 18px 28px; max-width: 1400px; margin: 0 auto; }
        .card { background: #141b2d; border: 1px solid #26304a; border-radius: 12px; padding: 16px 18px; }
        .card h2 { font-size: 13px; text-transform: uppercase; letter-spacing: 1.2px; color: #93a4c6; margin: 0 0 12px; }
        .metrics { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
        .metric { background: #0f1420; border: 1px solid #26304a; border-radius: 8px; padding: 10px 12px; }
        .metric b { display: block; font-size: 20px; color: #7fa7ff; }
        .metric span { font-size: 11px; color: #93a4c6; }
        .statusline { display: flex; align-items: center; gap: 10px; margin: 4px 0 14px; }
        .lamp { width: 12px; height: 12px; border-radius: 50%; background: #556; }
        .lamp.Running { background: #3dd68c; box-shadow: 0 0 8px #3dd68c88; }
        .lamp.Paused { background: #f5c04e; }
        .lamp.Stopped, .lamp.Failed { background: #ef5f6b; }
        .lamp.Created, .lamp.Lobby { background: #7fa7ff; }
        .timeline { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 8px; }
        .chip { border: 1px solid #26304a; background: #0f1420; border-radius: 999px; padding: 3px 10px; font-size: 11px; color: #93a4c6; }
        .chip.on { border-color: #3dd68c; color: #3dd68c; }
        button { background: #1d2b4a; color: #e8ecf4; border: 1px solid #33456e; border-radius: 8px; padding: 7px 12px; cursor: pointer; font-size: 12px; }
        button:hover { background: #25375f; }
        button.primary { background: #2456c4; border-color: #3a6ad4; }
        button.danger { background: #7c2733; border-color: #a33a48; }
        .row { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
        table { width: 100%; border-collapse: collapse; font-size: 12px; }
        th { text-align: left; color: #93a4c6; font-weight: 500; border-bottom: 1px solid #26304a; padding: 6px 8px; }
        td { border-bottom: 1px solid #1b2338; padding: 6px 8px; vertical-align: top; }
        code { background: #0f1420; border: 1px solid #26304a; border-radius: 4px; padding: 1px 5px; font-size: 11px; }
        textarea { width: 100%; min-height: 120px; background: #0f1420; color: #d7e2f5; border: 1px solid #26304a; border-radius: 8px; padding: 10px; font-family: Consolas, monospace; font-size: 12px; }
        input { background: #0f1420; color: #d7e2f5; border: 1px solid #26304a; border-radius: 6px; padding: 6px 8px; font-size: 12px; width: 110px; }
        .log { max-height: 190px; overflow: auto; font-size: 11px; color: #9fb0cf; line-height: 1.7; }
        .ok { color: #3dd68c; } .err { color: #ef5f6b; }
        .two { display: grid; grid-template-columns: 1fr 1fr; gap: 18px; }
        .subtle { font-size: 11px; color: #93a4c6; margin-bottom: 8px; }
        .scope { margin: 6px 0; padding: 8px 10px; border-left: 2px solid #33507f; }
        .scope.depth-0 { border-color: #7fa7ff; }
        .scope-id { font-family: Consolas, monospace; color: #7fa7ff; font-size: 12px; }
        .scope-keys { margin-top: 5px; display: flex; flex-wrap: wrap; gap: 4px; }
        .scope-keys code { font-size: 10px; }
        .trow { font-size: 12px; padding: 4px 0; border-bottom: 1px solid #1b2338; }
        .trow b { color: #7fa7ff; font-weight: 500; }
        """;

    private const string Script = """
        const $ = (id) => document.getElementById(id);
        const log = (msg, ok) => {
          const line = document.createElement('div');
          line.innerHTML = (ok === true ? '<span class="ok">✔</span> ' : ok === false ? '<span class="err">✖</span> ' : '') + msg;
          $('log').prepend(line);
        };
        const post = async (url, body) => {
          const res = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: body ? JSON.stringify(body) : undefined });
          const data = await res.json().catch(() => ({}));
          if (!res.ok) { log('POST ' + url + ': ' + (data.error || res.status), false); }
          return data;
        };
        const STATUS_CHAIN = ['Created','Lobby','Running','Paused','Stopped','Finished','Failed'];
        const renderScopes = (data) => {
          const rows = (data.scopes || []).map(s =>
            '<div class="scope depth-' + s.depth + '">' +
            '<span class="scope-id">' + s.id + '</span>' +
            (s.isRoot ? ' <span class="chip on">root</span>' : ' <span class="chip">game</span>') +
            '<div class="scope-keys">' + (s.registrations || []).map(r => '<code>' + r.key + '</code>').join(' ') + '</div>' +
            '</div>').join('');
          $('scopeTree').innerHTML = rows || '— пусто —';
          const threads = Object.entries(data.threadScopeMap || {})
            .map(([tid, sid]) => '<div class="trow"><b>' + tid + '</b> → ' + sid + '</div>').join('');
          $('threadMap').innerHTML = threads || '— нет активных потоков —';
        };
        async function refresh() {
          try {
            const state = await (await fetch('/api/state')).json();
            $('gameId').textContent = state.gameId;
            $('lamp').className = 'lamp ' + state.status;
            $('status').textContent = state.status;
            $('tick').textContent = state.tick;
            $('seq').textContent = state.sequence;
            $('queue').textContent = state.queueCount != null ? state.queueCount : 0;
            $('objects').textContent = (state.objects || []).length;
            const idx = STATUS_CHAIN.indexOf(state.status);
            document.querySelectorAll('.chip[data-step]').forEach(c =>
              c.classList.toggle('on', STATUS_CHAIN.indexOf(c.dataset.step) <= idx));
            const rules = await (await fetch('/api/rules')).json();
            $('rulesCount').textContent = (rules || []).length;
            $('rulesList').textContent = (rules || []).length ? rules.join(', ') : '— нет правил —';
            renderScopes(await (await fetch('/api/scopes')).json());
            const rows = (state.objects || []).map(o =>
              '<tr><td><code>' + o.id + '</code></td><td>' + o.type + '</td><td>' +
              (o.destroyed ? '<span class="err">destroyed</span>' : '<span class="ok">alive</span>') +
              '</td><td>' + Object.entries(o.properties || {}).map(([k, v]) =>
                k + '=' + (v && v.$type === 'Vector2' ? ('(' + v.x + ', ' + v.y + ')') : JSON.stringify(v))).join(', ') +
              '</td></tr>').join('');
            $('objectsBody').innerHTML = rows || '<tr><td colspan="4">— пусто —</td></tr>';
          } catch (e) { log('state: ' + e.message, false); }
        }
        async function sendCommand() {
          const delta = { x: Number($('dx').value || 0), y: Number($('dy').value || 0) };
          const body = { key: $('cmdKey').value, arguments: { objectId: 'ship-1', delta: delta },
            idempotencyKey: 'ui-' + crypto.randomUUID() };
          const r = await post('/api/commands', body);
          if (r.accepted) { log('команда ' + r.commandKey + ' принята (seq=' + r.sequence + ')', true); }
          refresh();
        }
        async function tick() { const r = await post('/api/tick');
          if (r.commandExecuted) { log('тик: ' + r.commandKey + (r.error ? ' — ' + r.error : ''), !r.error); }
          refresh(); }
        async function addRule() {
          let spec;
          try { spec = JSON.parse($('ruleSpec').value); } catch (e) { log('JSON правила: ' + e.message, false); return; }
          const r = await post('/api/rules', spec);
          if (r.added) { log('правило «' + r.rule + '» добавлено', true); }
          refresh();
        }
        window.addEventListener('DOMContentLoaded', () => {
          ['pause','resume','stop','softStop','restart'].forEach(id =>
            $('' + id).onclick = async () => { const r = await post('/api/' + id.toLowerCase());
              log('операция ' + id + ' выполнена', true); refresh(); });
          $('send').onclick = sendCommand; $('tickBtn').onclick = tick; $('addRule').onclick = addRule;
          refresh(); setInterval(refresh, 2500);
        });
        """;

    public static readonly string HtmlDashboard = Build();

    private static string Build()
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'><title>AdaptiveGame — запуск</title>");
        html.AppendLine("<style>").Append(Style).AppendLine("</style></head><body>");
        html.AppendLine("""
                <header><h1>AdaptiveGame — визуализированный запуск</h1><span id="gameId">—</span><a href="/arena" style="margin-left:auto;color:#7fa7ff;font-size:13px">арена →</a></header>
                <main>
                  <section>
                    <div class="card">
                      <h2>Состояние игры</h2>
                      <div class="statusline"><div id="lamp" class="lamp"></div><b id="status">—</b></div>
                      <div class="timeline">
                        <span class="chip" data-step="Created">created</span>
                        <span class="chip" data-step="Lobby">lobby</span>
                        <span class="chip" data-step="Running">running</span>
                        <span class="chip" data-step="Paused">paused</span>
                        <span class="chip" data-step="Stopped">stopped</span>
                      </div>
                      <div class="metrics" style="margin-top:14px">
                        <div class="metric"><b id="tick">0</b><span>tick</span></div>
                        <div class="metric"><b id="seq">0</b><span>sequence</span></div>
                        <div class="metric"><b id="queue">0</b><span>queue</span></div>
                        <div class="metric"><b id="objects">0</b><span>objects</span></div>
                        <div class="metric"><b id="rulesCount">0</b><span>rules</span></div>
                      </div>
                      <div class="row" style="margin-top:14px">
                        <button class="primary" id="tickBtn">▶ Tick</button>
                        <button id="pause">⏸ Pause</button>
                        <button id="resume">⏵ Resume</button>
                        <button id="softStop">⏹ SoftStop</button>
                        <button class="danger" id="stop">⏹ Stop</button>
                        <button id="restart">⟳ Restart</button>
                      </div>
                      <div class="row">
                        <input id="cmdKey" value="Movement">
                        <input id="dx" value="1" title="dx"><input id="dy" value="0" title="dy">
                        <button class="primary" id="send">Отправить команду</button>
                      </div>
                    </div>
                    <div class="card" style="margin-top:18px">
                      <h2>Конструктор правил</h2>
                      <textarea id="ruleSpec" spellcheck="false">{"name":"FuelMustStayPositive","mode":"assert","conditions":[{"left":{"kind":"property","reference":"Fuel"},"comparison":">=","right":{"kind":"const","number":0}}]}</textarea>
                      <div class="row" style="margin-top:8px"><button class="primary" id="addRule">+ Добавить правило</button></div>
                      <div class="log" id="rulesList">— нет правил —</div>
                    </div>
                  </section>
                  <section class="two">
                    <div class="card" style="grid-column: 1 / -1">
                      <h2>Объекты мира</h2>
                      <table><thead><tr><th>id</th><th>type</th><th>status</th><th>properties</th></tr></thead>
                      <tbody id="objectsBody"></tbody></table>
                    </div>
                    <div class="card" style="grid-column: 1 / -1">
                      <h2>Скоупы и потоки</h2>
                      <div class="two">
                        <div>
                          <div class="subtle">Дерево scope (root → игра): регистрации команд и стратегий</div>
                          <div id="scopeTree" class="log">—</div>
                        </div>
                        <div>
                          <div class="subtle">Thread-local: какой поток в каком scope (GameScopes.ThreadScopeMap)</div>
                          <div id="threadMap" class="log">—</div>
                        </div>
                      </div>
                    </div>
                    <div class="card" style="grid-column: 1 / -1">
                      <h2>Журнал операций</h2>
                      <div class="log" id="log"></div>
                    </div>
                  </section>
                </main>
                """);
        html.AppendLine("<script>").Append(Script).AppendLine("</script></body></html>");
        return html.ToString();
    }
}
