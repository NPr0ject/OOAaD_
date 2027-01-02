using System.Text;

namespace GameEngine.Http;

/// <summary>
/// Арена: живой просмотр игры поверх HTTP API. Canvas рисует объекты с
/// свойством Position (цвет по команде, поворот по Angle/Direction/Velocity,
/// полоски Fuel/HP/Ammo, шлейфы), опрос состояния чередуется с лентой событий,
/// движение интерполируется между тиками, эффекты (взрывы, ударные волны)
/// рождаются из событий движка. Управление: авто-тик, шаг, пауза, рестарт.
/// </summary>
public static class ArenaPage
{
    private const string Style = """
        :root { color-scheme: dark; }
        * { box-sizing: border-box; }
        body { font-family: 'Segoe UI', system-ui, sans-serif; margin: 0; background: #0a0f1c; color: #e8ecf4; }
        header { padding: 14px 24px; background: #10182b; border-bottom: 1px solid #26304a; display: flex; gap: 16px; align-items: baseline; }
        h1 { font-size: 18px; margin: 0; letter-spacing: .4px; }
        #gameId { color: #7fa7ff; font-size: 13px; }
        header a { color: #93a4c6; font-size: 12px; margin-left: auto; }
        main { display: grid; grid-template-columns: 320px 1fr; gap: 16px; padding: 16px 24px; height: calc(100vh - 55px); }
        .card { background: #10182b; border: 1px solid #26304a; border-radius: 12px; padding: 14px 16px; overflow: auto; }
        .card h2 { font-size: 12px; text-transform: uppercase; letter-spacing: 1.2px; color: #93a4c6; margin: 0 0 10px; }
        #arenaCard { display: flex; flex-direction: column; padding: 10px; }
        #wrap { position: relative; flex: 1; min-height: 0; }
        canvas { position: absolute; inset: 0; width: 100%; height: 100%; border-radius: 10px; background: #0a0f1c; }
        .pills { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
        .pill { background: #0a0f1c; border: 1px solid #26304a; border-radius: 999px; padding: 4px 12px; font-size: 11px; color: #93a4c6; }
        .pill b { color: #e8ecf4; }
        .pill .on { color: #3dd68c; }
        button { background: #1d2b4a; color: #e8ecf4; border: 1px solid #33456e; border-radius: 8px; padding: 7px 12px; cursor: pointer; font-size: 12px; }
        button:hover { background: #25375f; }
        button.primary { background: #2456c4; border-color: #3a6ad4; }
        button.danger { background: #7c2733; border-color: #a33a48; }
        input { background: #0a0f1c; color: #d7e2f5; border: 1px solid #26304a; border-radius: 6px; padding: 6px 8px; font-size: 12px; }
        #cmdArgs { font-family: Consolas, monospace; }
        .row { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 10px; }
        .unit { border: 1px solid #1b2338; border-left: 3px solid #33507f; border-radius: 8px; padding: 8px 10px; margin-bottom: 8px; font-size: 11px; }
        .unit b { color: #7fa7ff; font-size: 12px; }
        .unit .dead { color: #ef5f6b; font-size: 10px; }
        .unit pre { margin: 4px 0 0; font-family: Consolas, monospace; color: #9fb0cf; font-size: 10.5px; white-space: pre-wrap; }
        .unit .cmds { margin-top: 6px; display: flex; gap: 6px; flex-wrap: wrap; }
        button.cmd { padding: 2px 9px; font-size: 10px; border-radius: 6px; }
        label.toggle { font-size: 12px; color: #93a4c6; display: flex; align-items: center; gap: 6px; cursor: pointer; }
        .log { max-height: 260px; overflow: auto; font-size: 11px; color: #9fb0cf; line-height: 1.6; }
        .log .t { color: #5b6c8f; }
        .ok { color: #3dd68c; } .err { color: #ef5f6b; }
        #banner { position: absolute; left: 0; right: 0; top: 40%; text-align: center; font-size: 30px; font-weight: 700; color: #fbbf24; text-shadow: 0 0 24px #fbbf2488; pointer-events: none; }
        .hint { color: #93a4c6; font-size: 11px; line-height: 1.45; margin: 0 0 9px; }
        """;

    private const string Script = """
        const $ = (id) => document.getElementById(id);
        const canvas = $('arena'), ctx = canvas.getContext('2d');
        const PALETTE = ['#38bdf8', '#f59e0b', '#a78bfa', '#22c55e', '#f472b6', '#fbbf24', '#2dd4bf', '#fb7185'];
        const teamColor = (() => {
          const map = {};
          let next = 0;
          return (team) => {
            const key = String(team || 'none');
            if (map[key] === undefined) { map[key] = PALETTE[next % PALETTE.length]; next += 1; }
            return map[key];
          };
        })();
        const state = {
          objects: [], prev: {}, seen: {}, lastSeenAt: 0, pollMs: 120,
          trails: {}, lastPos: {}, seenEvent: -1, events: [], winner: null,
          log: [], particles: [], waves: [], stars: [], view: null
        };
        for (let i = 0; i < 90; i += 1) {
          state.stars.push({ x: Math.random(), y: Math.random(), r: Math.random() * 1.2 + 0.3, a: Math.random() * 0.5 + 0.1 });
        }
        const prop = (o, name) => {
          const key = Object.keys(o.properties || {}).find(k => k.toLowerCase() === name.toLowerCase());
          return key === undefined ? undefined : o.properties[key];
        };
        const vec = (v) => (v && typeof v.x === 'number' && typeof v.y === 'number') ? { x: v.x, y: v.y } : null;
        const num = (v) => typeof v === 'number' ? v : null;
        const angleRad = (a) => {
          if (a && typeof a.numerator === 'number') { return (a.numerator / a.denominator) * Math.PI * 2; }
          if (typeof a === 'number') { return a; }
          return null;
        };
        const fmt = (v) => {
          const p = vec(v);
          if (p) { return '(' + p.x + ', ' + p.y + ')'; }
          if (v && typeof v.numerator === 'number') { return v.numerator + '/' + v.denominator + ' оборота'; }
          return JSON.stringify(v);
        };
        const logLine = (type, message, ok) => {
          state.log.unshift({ type, message: String(message === undefined ? '' : message), ok });
          if (state.log.length > 60) { state.log.pop(); }
          $('feed').innerHTML = state.log.map(l =>
            '<div><span class="t">[' + l.type + ']</span> ' + (l.ok === false ? '<span class="err">' : '') +
            l.message.replace(/</g, '&lt;') + (l.ok === false ? '</span>' : '') + '</div>').join('');
        };
        const eventNames = {
          ProjectileSpawned: 'выстрел', AmmoSpent: 'патрон', DamageTaken: 'урон', ObjectDestroyed: 'объект уничтожен',
          CollisionDetected: 'столкновение', GameFinished: 'матч завершён', ActionRejected: 'действие отклонено',
          ObjectCreated: 'объект создан', GameStarted: 'матч начат', RuleFailed: 'правило нарушено'
        };
        const explode = (x, y, color, count, power) => {
          // Частицы не бесконечны: при длинных боях старые вытесняются новыми.
          const room = Math.max(0, 320 - state.particles.length);
          const spawn = Math.min(count, room);
          for (let i = 0; i < spawn; i += 1) {
            const a = Math.random() * Math.PI * 2, v = (0.3 + Math.random()) * power;
            state.particles.push({ x, y, vx: Math.cos(a) * v, vy: Math.sin(a) * v, life: 1, decay: 0.02 + Math.random() * 0.04, size: 1.5 + Math.random() * 2.5, color });
          }
          state.waves.push({ x, y, r: 0.5, maxR: power * 5, life: 1, color });
        };
        const applyEvents = (feed) => {
          for (const e of feed.events || []) {
            // Тиковый шум (каждый тик и каждый шаг дрейфа) не тащим в журнал:
            // счётчик тиков и так видно в плашках состояния.
            if (e.type !== 'TickCompleted' && e.type !== 'ObjectMoved') { logLine(eventNames[e.type] || e.type, e.message, !/Rejected|Failed|Denied/.test(e.type)); }
            const at = (id) => state.lastPos[id] || null;
            const posOf = (id) => {
              const p = at(id);
              return p ? [p.x, p.y] : null;
            };
            if (e.type === 'ObjectDestroyed') {
              const p = posOf(e.data.objectId);
              if (p) { explode(p[0], p[1], '#ef4444', 46, 2.6); }
            } else if (e.type === 'CollisionDetected') {
              const a = posOf(e.data.firstId), b = posOf(e.data.secondId);
              const m = (a && b) ? [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2] : a;
              if (m) { explode(m[0], m[1], '#fde047', 26, 1.6); }
            } else if (e.type === 'ObjectCreated' || e.type === 'Spawned') {
              const p = posOf(e.data.objectId);
              if (p) { state.waves.push({ x: p[0], y: p[1], r: 0.3, maxR: 3, life: 1, color: '#3dd68c' }); }
            }
            if (e.index >= state.seenEvent) { state.seenEvent = e.index + 1; }
          }
        };
        const readState = (s) => {
          const prev = {};
          for (const o of state.objects) {
            const p = prop(o, 'Position');
            const v = vec(p);
            if (v && !o.destroyed) { prev[o.id] = v; }
          }
          state.prev = prev;
          state.objects = s.objects || [];
          state.gameId = s.gameId;
          state.status = s.statusName || String(s.status || '');
          state.tick = s.tick;
          state.queue = s.queueCount;
          state.autoTick = s.autoTick;
          state.winner = s.winnerTeam;
          state.lastSeenAt = performance.now();
          for (const o of state.objects) {
            if (o.destroyed) {
              // Мёртвый объект не рисует шлейф: история полёта исчезает вместе с ним.
              delete state.trails[o.id];
              continue;
            }
            const v = vec(prop(o, 'Position'));
            if (v && !o.destroyed) {
              state.lastPos[o.id] = v;
              const tr = state.trails[o.id] || (state.trails[o.id] = []);
              const last = tr[tr.length - 1];
              if (!last || last[0] !== v.x || last[1] !== v.y) {
                tr.push([v.x, v.y]);
                if (tr.length > 40) { tr.shift(); }
              }
            }
          }
        };
        const poll = async () => {
          try {
            const [stateRes, eventsRes] = await Promise.all([
              fetch('/api/state'), fetch('/api/events?after=' + state.seenEvent)]);
            readState(await stateRes.json());
            $('gameId').textContent = state.gameId || '—';
            applyEvents(await eventsRes.json());
            $('stStatus').textContent = state.status || '—';
            $('stTick').textContent = state.tick ?? 0;
            $('stQueue').textContent = state.queue ?? 0;
            $('stAuto').textContent = state.autoTick ? 'ON' : 'off';
            renderUnits();
            $('banner').textContent = state.status === 'Finished'
              ? ('🏁 ' + (state.winner ? 'Победила команда ' + state.winner : 'Игра завершена')) : '';
          } catch (e) { logLine('HTTP', String(e.message || e), false); }
        };
        const renderUnits = () => {
          const cards = (state.objects || []).filter(o => !o.destroyed).map(o => {
            const props = Object.entries(o.properties || {})
              .filter(([k]) => k.toLowerCase() !== 'team')
              .map(([k, v]) => k + ' = ' + fmt(v)).join('\n');
            const team = prop(o, 'team');
            const cmds = (o.commands || []).map(k =>
              '<button class="cmd" data-id="' + o.id + '" data-key="' + k + '">▸ ' + k + '</button>').join('');
            const cmdRow = cmds ? '<div class="cmds">' + cmds + '</div>' : '';
            return '<div class="unit" style="border-left-color:' + teamColor(team) + '">' +
              '<b>' + o.id + '</b> · ' + o.type + ' · ' + (team || '—') +
              '<pre>' + (props || '—') + '</pre>' + cmdRow + '</div>';
          }).join('');
          $('units').innerHTML = cards || '<div class="t">— нет живых объектов —</div>';
          syncDefaults();
        };
        const syncDefaults = () => {
          const live = (state.objects || []).filter(o => !o.destroyed && (o.commands || []).length);
          const key = $('cmdKey').value.trim();
          const id = $('cmdId').value.trim();
          const valid = live.some(o => o.id === id && (o.commands || []).includes(key));
          if (!valid) {
            const first = live[0];
            $('cmdKey').value = first ? first.commands[0] : '';
            $('cmdId').value = first ? first.id : '';
          }
        };
        const resize = () => {
          const dpr = window.devicePixelRatio || 1;
          const rect = canvas.getBoundingClientRect();
          canvas.width = Math.max(1, rect.width * dpr);
          canvas.height = Math.max(1, rect.height * dpr);
          ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        };
        const view = () => {
          let minX = -10, minY = -10, maxX = 10, maxY = 10;
          for (const o of state.objects) {
            const v = vec(prop(o, 'Position'));
            if (!v || o.destroyed) { continue; }
            minX = Math.min(minX, v.x); maxX = Math.max(maxX, v.x);
            minY = Math.min(minY, v.y); maxY = Math.max(maxY, v.y);
          }
          const padX = Math.max(4, (maxX - minX) * 0.12), padY = Math.max(4, (maxY - minY) * 0.12);
          const target = { minX: minX - padX, minY: minY - padY, maxX: maxX + padX, maxY: maxY + padY };
          if (!state.view) { state.view = target; return state.view; }
          const s = state.view;
          const k = 0.12;
          s.minX += (target.minX - s.minX) * k; s.minY += (target.minY - s.minY) * k;
          s.maxX += (target.maxX - s.maxX) * k; s.maxY += (target.maxY - s.maxY) * k;
          return s;
        };
        const posAt = (o, alpha) => {
          const cur = vec(prop(o, 'Position'));
          if (!cur || o.destroyed) { return null; }
          const before = state.prev[o.id];
          if (!before) { return cur; }
          return { x: before.x + (cur.x - before.x) * alpha, y: before.y + (cur.y - before.y) * alpha };
        };
        const draw = () => {
          const w = canvas.clientWidth, h = canvas.clientHeight;
          ctx.clearRect(0, 0, w, h);
          for (const st of state.stars) {
            ctx.fillStyle = 'rgba(210, 228, 255, ' + st.a + ')';
            ctx.beginPath(); ctx.arc(st.x * w, st.y * h, st.r, 0, Math.PI * 2); ctx.fill();
          }
          const b = view();
          const pad = 40;
          // Масшимент не ужимается бесконечно: слишком разошедшиеся объекты
          // уходят за кадр, но картинка остаётся читаемой.
          const scale = Math.max(9, Math.min((w - pad * 2) / (b.maxX - b.minX), (h - pad * 2) / (b.maxY - b.minY)));
          const cx = w / 2, cy = h / 2;
          const midX = (b.minX + b.maxX) / 2, midY = (b.minY + b.maxY) / 2;
          const toScreen = (gx, gy) => [cx + (gx - midX) * scale, cy - (gy - midY) * scale];
          const alpha = Math.min(1, (performance.now() - state.lastSeenAt) / state.pollMs);
          const [lx, ty] = toScreen(b.minX, b.maxY), [rx, by] = toScreen(b.maxX, b.minY);
          ctx.fillStyle = 'rgba(10, 17, 36, 0.55)';
          ctx.fillRect(lx, ty, rx - lx, by - ty);
          ctx.strokeStyle = 'rgba(56, 189, 248, 0.4)';
          ctx.lineWidth = 2;
          ctx.strokeRect(lx, ty, rx - lx, by - ty);
          for (const id in state.trails) {
            const tr = state.trails[id];
            if (tr.length < 2) { continue; }
            const o = state.objects.find(x => x.id === id);
            ctx.strokeStyle = teamColor(o ? prop(o, 'team') : null) + '3a';
            ctx.lineWidth = 2;
            ctx.beginPath();
            tr.forEach((pt, i) => {
              const [sx, sy] = toScreen(pt[0], pt[1]);
              if (i === 0) { ctx.moveTo(sx, sy); } else { ctx.lineTo(sx, sy); }
            });
            ctx.stroke();
          }
          for (const o of state.objects) {
            if (o.destroyed) { continue; }
            const g = posAt(o, alpha);
            if (!g) { continue; }
            const [sx, sy] = toScreen(g.x, g.y);
            const color = teamColor(prop(o, 'team'));
            const dir = vec(prop(o, 'Direction')) || vec(prop(o, 'Velocity'));
            const ang = angleRad(prop(o, 'Angle')) ||
              (dir && (dir.x || dir.y) ? Math.atan2(dir.y, dir.x) : 0);
            ctx.fillStyle = color + '22';
            ctx.beginPath(); ctx.arc(sx, sy, 17, 0, Math.PI * 2); ctx.fill();
            const vel = vec(prop(o, 'Velocity'));
            if (vel && (vel.x || vel.y)) {
              const [vx, vy] = toScreen(g.x + vel.x, g.y + vel.y);
              ctx.strokeStyle = color + '99';
              ctx.setLineDash([3, 3]); ctx.lineWidth = 1.3;
              ctx.beginPath(); ctx.moveTo(sx, sy); ctx.lineTo(vx, vy); ctx.stroke();
              ctx.setLineDash([]);
            }
            ctx.save();
            ctx.translate(sx, sy); ctx.rotate(-ang);
            ctx.shadowColor = color; ctx.shadowBlur = 12;
            ctx.fillStyle = color; ctx.strokeStyle = '#ffffff'; ctx.lineWidth = 1.5;
            ctx.beginPath();
            ctx.moveTo(14, 0); ctx.lineTo(-9, -8); ctx.lineTo(-5, 0); ctx.lineTo(-9, 8);
            ctx.closePath(); ctx.fill(); ctx.stroke();
            ctx.restore();
            const bars = [['Fuel', '#84cc16'], ['Hp', '#ef5f6b'], ['Health', '#ef5f6b'], ['Ammo', '#f59e0b']];
            let barY = sy - 22;
            for (const [key, barColor] of bars) {
              const value = num(prop(o, key));
              if (value === null) { continue; }
              const max = num(prop(o, 'Max' + key)) || Math.max(1, value);
              const pct = Math.max(0, Math.min(1, value / max));
              ctx.fillStyle = 'rgba(0,0,0,0.6)';
              ctx.fillRect(sx - 17, barY, 34, 4);
              ctx.fillStyle = barColor;
              ctx.fillRect(sx - 17, barY, 34 * pct, 4);
              barY -= 6;
            }
            ctx.fillStyle = '#eaf0ff';
            ctx.font = 'bold 10px monospace';
            ctx.textAlign = 'center';
            ctx.fillText(o.id, sx, sy + 30);
            ctx.textAlign = 'left';
          }
          for (let i = state.waves.length - 1; i >= 0; i -= 1) {
            const wv = state.waves[i];
            wv.r += (wv.maxR - wv.r) * 0.14; wv.life -= 0.05;
            if (wv.life <= 0) { state.waves.splice(i, 1); continue; }
            const [sx, sy] = toScreen(wv.x, wv.y);
            ctx.strokeStyle = wv.color;
            ctx.globalAlpha = Math.max(0, wv.life);
            ctx.lineWidth = 2.5;
            ctx.beginPath(); ctx.arc(sx, sy, wv.r * scale, 0, Math.PI * 2); ctx.stroke();
            ctx.globalAlpha = 1;
          }
          for (let i = state.particles.length - 1; i >= 0; i -= 1) {
            const p = state.particles[i];
            p.x += p.vx; p.y += p.vy; p.life -= p.decay;
            if (p.life <= 0) { state.particles.splice(i, 1); continue; }
            const [sx, sy] = toScreen(p.x, p.y);
            ctx.globalAlpha = Math.max(0, p.life);
            ctx.fillStyle = p.color;
            ctx.beginPath(); ctx.arc(sx, sy, p.size, 0, Math.PI * 2); ctx.fill();
            ctx.globalAlpha = 1;
          }
          requestAnimationFrame(draw);
        };
        const post = async (url, body) => {
          try {
            const res = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' },
              body: body ? JSON.stringify(body) : undefined });
            const data = await res.json().catch(() => ({}));
            logLine('POST ' + url, res.ok ? 'выполнено' : (data.error || res.status), res.ok);
            return data;
          } catch (e) { logLine('POST ' + url, String(e.message || e), false); return null; }
        };
        let sendSeq = 0;
        const send = async (key, id, args, tag) => {
          const r = await post('/api/commands', { key, arguments: { ...(args || {}), objectId: id },
            idempotencyKey: (tag || 'ui') + '-' + (++sendSeq) + '-' + Math.random().toString(16).slice(2, 8) });
          if (r && r.accepted) { logLine('command', key + ' → ' + id + ' принята (seq=' + r.sequence + ')', true); }
          return r;
        };
        const sendCommand = async () => {
          let args = {};
          try { args = JSON.parse($('cmdArgs').value || '{}'); } catch (e) { logLine('args', 'JSON аргументов: ' + e.message, false); return; }
          await send($('cmdKey').value.trim(), $('cmdId').value.trim(), args);
          poll();
        };
        // Авто-огонь: пока включён и игра идёт, живые объекты с командами
        // стреляют по кругу — каждый интервал следующий объект выполняет
        // свою первую capability.
        let autoIndex = 0;
        setInterval(() => {
          if (!$('autofire').checked || state.status !== 'Running') { return; }
          const actors = (state.objects || []).filter(o => !o.destroyed && (o.commands || []).length);
          if (!actors.length) { return; }
          const actor = actors[autoIndex % actors.length];
          autoIndex += 1;
          send(actor.commands[0], actor.id, {}, 'auto');
        }, 700);
        window.addEventListener('resize', resize);
        window.addEventListener('DOMContentLoaded', () => {
          resize();
          $('send').onclick = sendCommand;
          // Кнопки команд на карточках объектов: клик отправляет команду объекту.
          $('units').addEventListener('click', (e) => {
            const b = e.target.closest('button.cmd');
            if (b) { send(b.dataset.key, b.dataset.id, {}, 'card'); }
          });
          $('play').onclick = async () => {
            if (state.status === 'Paused') { await post('/api/resume'); }
            await post('/api/auto-tick', { intervalMs: 250 });
            poll();
          };
          $('pause').onclick = async () => {
            await post('/api/auto-tick/stop');
            if (state.status === 'Running') { await post('/api/pause'); }
            poll();
          };
          $('step').onclick = async () => { await post('/api/tick'); poll(); };
          $('restart').onclick = async () => { await post('/api/restart'); poll(); };
          $('stop').onclick = async () => { await post('/api/stop'); poll(); };
          poll();
          setInterval(poll, state.pollMs);
          requestAnimationFrame(draw);
        });
        """;

    public static readonly string HtmlArena = Build();

    private static string Build()
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'><title>AdaptiveGame — арена</title>");
        html.AppendLine("<style>").Append(Style).AppendLine("</style></head><body>");
        html.AppendLine("""
                <header><h1>AdaptiveGame — арена</h1><span id="gameId">—</span><a href="/">← панель управления</a></header>
                <main>
                  <section>
                    <div class="card" style="height:auto">
                      <h2>Управление</h2>
                      <div class="pills">
                        <span class="pill">статус: <b id="stStatus">—</b></span>
                        <span class="pill">tick: <b id="stTick">0</b></span>
                        <span class="pill">очередь: <b id="stQueue">0</b></span>
                        <span class="pill">авто-тик: <b id="stAuto">off</b></span>
                      </div>
                      <div class="hint">«Играть» запускает автотик: каждый тик двигает объекты, тратит топливо и применяет команды. Обезвредьте соперника (HP = 0) — команда победит.</div>
                      <div class="row">
                        <button class="primary" id="play">▶ Играть</button>
                        <button id="pause">⏸ Пауза</button>
                        <button id="step">+1 тик</button>
                      </div>
                      <div class="row">
                        <button id="restart">⟳ Рестарт</button>
                        <button class="danger" id="stop">⏹ Стоп</button>
                        <label class="toggle"><input type="checkbox" id="autofire"> авто-огонь</label>
                      </div>
                      <div class="row" style="margin-top:2px">
                        <input id="cmdKey" value="Fire" title="capability" style="width:96px">
                        <input id="cmdId" value="red" title="объект" style="width:80px">
                        <input id="cmdArgs" value="{}" title="аргументы JSON" style="width:110px">
                        <button class="primary" id="send">Отправить</button>
                      </div>
                    </div>
                    <div class="card" style="height:auto; margin-top:16px">
                      <h2>Объекты</h2>
                      <div id="units">—</div>
                    </div>
                    <div class="card" style="height:auto; margin-top:16px">
                      <h2>Лента событий</h2>
                      <div class="log" id="feed">—</div>
                    </div>
                  </section>
                  <div class="card" id="arenaCard">
                    <div id="wrap"><canvas id="arena"></canvas><div id="banner"></div></div>
                  </div>
                </main>
                """);
        html.AppendLine("<script>").Append(Script).AppendLine("</script></body></html>");
        return html.ToString();
    }
}
