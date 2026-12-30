using System.Text;

namespace GameEngine.Http;

/// <summary>
/// Серверная витрина матчей: выбор игры, canvas-арена, команды, события и
/// управление автотиком поверх /api/matches. Страница не знает конкретной игры:
/// рисует любые объекты DSL по Position/Team/Velocity/Angle/Fuel/HP/Ammo.
/// </summary>
internal static class ServerPortalPage
{
    private const string Css = """
        :root { --bg: #070d18; --panel: #0e1729; --panel2: #13213a; --line: #243554; --ink: #e7eefc; --muted: #8ea3c7; --accent: #5eead4; --gold: #fbbf24; --danger: #fb7185; }
        * { box-sizing: border-box; }
        body { margin: 0; min-height: 100vh; background: radial-gradient(900px 500px at 15% -10%, #16294a 0%, var(--bg) 55%); color: var(--ink); font: 13px/1.4 "Segoe UI", system-ui, sans-serif; }
        header { display: flex; align-items: center; gap: 14px; padding: 10px 18px; border-bottom: 1px solid var(--line); background: rgba(9, 15, 28, .92); position: sticky; top: 0; z-index: 5; }
        .brand { display: flex; align-items: center; gap: 8px; font-weight: 700; letter-spacing: .3px; white-space: nowrap; }
        .brand small { color: var(--muted); font-weight: 400; margin-left: 4px; }
        .dot { width: 9px; height: 9px; border-radius: 50%; background: var(--accent); box-shadow: 0 0 10px var(--accent); }
        .tabs { display: flex; gap: 6px; flex: 1; overflow-x: auto; padding: 2px; }
        .tab { border: 1px solid var(--line); background: var(--panel); color: var(--muted); border-radius: 7px; padding: 4px 10px; font-size: 11.5px; cursor: pointer; white-space: nowrap; }
        .tab.active { color: var(--ink); border-color: var(--accent); background: #132a31; }
        nav a { color: var(--accent); text-decoration: none; font-size: 12px; white-space: nowrap; }
        main { display: grid; grid-template-columns: 330px minmax(0, 1fr); gap: 12px; padding: 12px 16px 16px; height: calc(100vh - 48px); }
        .side { display: flex; flex-direction: column; gap: 10px; overflow: auto; padding-right: 2px; }
        .card { background: var(--panel); border: 1px solid var(--line); border-radius: 11px; padding: 11px 12px; }
        .card h2 { margin: 0 0 8px; font-size: 11px; text-transform: uppercase; letter-spacing: 1.1px; color: var(--muted); font-weight: 600; }
        .pills { display: flex; flex-wrap: wrap; gap: 5px; margin-bottom: 9px; }
        .pill { background: var(--panel2); border: 1px solid var(--line); border-radius: 999px; padding: 3px 9px; font-size: 11px; color: var(--muted); }
        .pill b { color: var(--ink); font-weight: 600; }
        .hint { color: var(--muted); font-size: 11px; line-height: 1.45; margin: 0 0 9px; }
        .hud { position: absolute; left: 12px; top: 10px; display: flex; gap: 7px; flex-wrap: wrap; pointer-events: none; }
        .hud span { background: rgba(7, 14, 24, .78); border: 1px solid var(--line); border-radius: 999px; padding: 4px 10px; font-size: 11px; color: var(--muted); }
        .hud b { color: var(--ink); }
        .btnrow { display: flex; flex-wrap: wrap; gap: 6px; }
        button { background: #172744; color: var(--ink); border: 1px solid #2b426d; border-radius: 7px; padding: 5px 10px; font-size: 11.5px; cursor: pointer; }
        button:hover { background: #1e3258; }
        button.primary { background: #0f6b63; border-color: #19a397; }
        button.danger { background: #5f2334; border-color: #8f334a; }
        input, select, textarea { background: var(--bg); color: var(--ink); border: 1px solid var(--line); border-radius: 6px; padding: 5px 7px; font: 11.5px "Consolas", monospace; }
        .cmdform { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; }
        .cmdform textarea { grid-column: 1 / -1; min-height: 42px; resize: vertical; }
        .cmdform button { grid-column: 1 / -1; }
        .unit { border: 1px solid var(--line); border-left: 3px solid var(--accent); border-radius: 8px; padding: 7px 8px; margin-bottom: 6px; background: #0b1324; }
        .unit b { font-size: 12px; }
        .unit .meta { color: var(--muted); font-size: 10.5px; margin: 2px 0 4px; }
        .unit pre { margin: 0; white-space: pre-wrap; color: #9fb4d8; font: 10.5px/1.35 "Consolas", monospace; }
        .unit .cmds { display: flex; flex-wrap: wrap; gap: 4px; margin-top: 6px; }
        .unit .cmds button { padding: 2px 7px; font-size: 10px; border-radius: 5px; }
        .feed { max-height: 180px; overflow: auto; font: 10.8px/1.5 "Consolas", monospace; color: #a9bcdf; }
        .feed .ev { border-bottom: 1px solid #142038; padding: 2px 0; }
        .feed .ev b { color: var(--accent); font-weight: 500; }
        .ok { color: var(--accent); } .err { color: var(--danger); }
        .stage { position: relative; min-width: 0; border: 1px solid var(--line); border-radius: 12px; background: #040914; overflow: hidden; }
        canvas { position: absolute; inset: 0; width: 100%; height: 100%; }
        #banner { position: absolute; left: 0; right: 0; top: 42%; text-align: center; font-size: 30px; font-weight: 800; color: var(--gold); text-shadow: 0 0 22px #fbbf2477; pointer-events: none; }
        .legend { position: absolute; left: 12px; bottom: 10px; display: flex; gap: 10px; font-size: 10.5px; color: var(--muted); pointer-events: none; }
        @media (max-width: 900px) { main { grid-template-columns: 1fr; height: auto; } .stage { min-height: 55vh; } }
        """;

    private const string Script = """
        const $ = (id) => document.getElementById(id);
        const api = '/api';
        const palette = ['#5eead4', '#fbbf24', '#a78bfa', '#fb7185', '#38bdf8', '#4ade80', '#f472b6', '#facc15'];
        const teamColors = (() => { const map = {}; let next = 0; return (team) => { const k = String(team || '—'); if (map[k] === undefined) { map[k] = palette[next % palette.length]; next += 1; } return map[k]; }; })();
        const st = { matchId: null, matches: [], objects: [], prev: {}, trails: {}, seen: -1, particles: [], waves: [], status: '', tick: 0, queue: 0, auto: false, winner: null, placement: 0, seq: 0, lastAt: 0, view: null, banner: '' };
        const prop = (o, name) => { const k = Object.keys(o.properties || {}).find(n => n.toLowerCase() === name.toLowerCase()); return k === undefined ? undefined : o.properties[k]; };
        const vec = (v) => (v && typeof v.x === 'number' && typeof v.y === 'number') ? { x: v.x, y: v.y } : null;
        const num = (v) => typeof v === 'number' ? v : null;
        const angle = (a) => { if (a && typeof a.numerator === 'number' && a.denominator) return (a.numerator / a.denominator) * Math.PI * 2; return typeof a === 'number' ? a : null; };
        const fmt = (v) => { const p = vec(v); if (p) return '(' + Number(p.x.toFixed(2)) + ', ' + Number(p.y.toFixed(2)) + ')'; if (v && typeof v.numerator === 'number') return v.numerator + '/' + v.denominator; return typeof v === 'object' ? JSON.stringify(v) : String(v); };
        const log = (text, ok) => { const row = document.createElement('div'); row.className = 'ev'; row.innerHTML = '<span class="' + (ok === false ? 'err' : 'ok') + '">•</span> ' + String(text).replace(/</g, '&lt;'); $('feed').prepend(row); while ($('feed').childElementCount > 80) $('feed').lastElementChild.remove(); };
        const eventNames = {
          ProjectileSpawned: 'выстрел', AmmoSpent: 'патрон', DamageTaken: 'урон', ObjectDestroyed: 'объект уничтожен',
          CollisionDetected: 'столкновение', GameFinished: 'матч завершён', ActionRejected: 'действие отклонено',
          ObjectCreated: 'объект создан', GameStarted: 'матч начат', GameMigrated: 'матч перенесён',
          RuleFailed: 'правило нарушено', GameStopped: 'игра остановлена'
        };
        const request = async (url, options) => { const response = await fetch(url, options); const raw = await response.text(); let data = {}; try { data = raw ? JSON.parse(raw) : {}; } catch (e) { data = { raw }; } if (!response.ok) throw new Error((data.error || data.status || response.status) + ' (' + response.status + ')'); return data; };
        const post = (url, body) => request(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });

        async function loadMatches() {
          try {
            st.matches = await request(api + '/matches');
            const queryId = new URLSearchParams(location.search).get('game');
            if (!st.matchId) st.matchId = queryId || (st.matches[0] && st.matches[0].id) || null;
            renderTabs();
            if (st.matchId) poll();
          } catch (e) { log('список матчей: ' + e.message, false); }
        }
        const renderTabs = () => {
          $('tabs').innerHTML = st.matches.map(m => '<button class="tab' + (m.id === st.matchId ? ' active' : '') + '" data-id="' + m.id + '">' + m.id + '</button>').join('');
        };
        const selectMatch = (id) => {
          st.matchId = id; st.objects = []; st.prev = {}; st.trails = {}; st.particles = []; st.waves = []; st.seen = -1; st.banner = ''; st.view = null;
          $('feed').innerHTML = '';
          history.replaceState(null, '', '/arena?game=' + encodeURIComponent(id));
          renderTabs(); poll();
        };
        const poll = async () => {
          if (!st.matchId) return;
          try {
            const base = api + '/matches/' + encodeURIComponent(st.matchId);
            const [state, feed] = await Promise.all([request(base), request(base + '/events?after=' + st.seen)]);
            applyState(state); applyEvents(feed); renderObjects(); syncDefaults();
          } catch (e) { $('sStatus').textContent = 'нет связи'; log('опрос: ' + e.message, false); }
        };
        const syncDefaults = () => {
          const live = (st.objects || []).filter(o => !o.destroyed && (o.commands || []).length);
          const key = $('cmdKey').value.trim();
          const id = $('cmdObject').value.trim();
          const valid = live.some(o => o.id === id && (o.commands || []).includes(key));
          if (!valid) {
            const first = live[0];
            $('cmdKey').value = first ? first.commands[0] : '';
            $('cmdObject').value = first ? first.id : '';
          }
        };
        const applyState = (s) => {
          const prev = {};
          for (const o of st.objects) { const v = vec(prop(o, 'Position')); if (v && !o.destroyed) prev[o.id] = v; }
          st.prev = prev; st.objects = s.objects || [];
          st.status = s.status || ''; st.tick = s.tick; st.seq = s.sequence; st.queue = s.queueCount; st.auto = !!s.autoTick; st.winner = s.winnerTeam || null; st.placement = s.placement; st.lastAt = performance.now();
          for (const o of st.objects) {
            if (o.destroyed) { delete st.trails[o.id]; continue; }
            const v = vec(prop(o, 'Position')); if (!v) continue;
            const trail = st.trails[o.id] || (st.trails[o.id] = []); const last = trail[trail.length - 1];
            if (!last || last.x !== v.x || last.y !== v.y) { trail.push(v); if (trail.length > 36) trail.shift(); }
          }
          $('sStatus').textContent = st.status; $('sTick').textContent = st.tick; $('sSeq').textContent = st.seq; $('sQueue').textContent = st.queue; $('sAuto').textContent = st.auto ? 'ON' : 'off'; $('sPlace').textContent = '#' + st.placement;
          $('btnPlay').textContent = st.status === 'Finished' ? 'Матч завершён' : (st.auto ? 'Тики идут' : 'Запустить тики');
          const fight = st.objects.filter(o => !o.destroyed && num(prop(o, 'HP')) !== null)
            .map(o => '<span>' + o.id + ' · HP <b>' + Math.max(0, num(prop(o, 'HP'))) + '</b> · топливо <b>' + (num(prop(o, 'Fuel')) ?? '—') + '</b></span>').join('');
          $('hud').innerHTML = '<span>тик <b>' + st.tick + '</b></span><span>команды <b>' + (st.auto ? 'авто' : 'вручную') + '</b></span>' + fight +
            (st.winner ? '<span>победитель <b>' + st.winner + '</b></span>' : '');
          $('banner').textContent = st.status === 'Finished' ? (st.winner ? 'Победа: ' + st.winner : 'Матч завершён') : '';
        };
        const explode = (x, y, color, count, power) => {
          const room = Math.max(0, 260 - st.particles.length); const n = Math.min(count, room);
          for (let i = 0; i < n; i += 1) { const a = Math.random() * Math.PI * 2; const v = (0.25 + Math.random()) * power; st.particles.push({ x, y, vx: Math.cos(a) * v, vy: Math.sin(a) * v, life: 1, decay: 0.018 + Math.random() * 0.035, size: 1.2 + Math.random() * 2.2, color }); }
          st.waves.push({ x, y, r: 0.4, max: power * 4.5, life: 1, color });
        };
        const applyEvents = (feed) => {
          for (const event of (feed.events || [])) {
            if (event.index >= st.seen) st.seen = event.index + 1;
            if (event.type !== 'TickCompleted' && event.type !== 'ObjectMoved') log((eventNames[event.type] || event.type) + ': ' + event.message, !/Rejected|Failed|Denied/.test(event.type));
            const posOf = (id) => { const o = st.objects.find(x => x.id === id); return o ? vec(prop(o, 'Position')) : null; };
            if (event.type === 'ObjectDestroyed') { const p = posOf((event.data || {}).objectId); if (p) explode(p.x, p.y, '#fb7185', 40, 2.4); }
            if (event.type === 'CollisionDetected') { const a = posOf((event.data || {}).firstId); const b = posOf((event.data || {}).secondId); const p = a && b ? { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 } : (a || b); if (p) explode(p.x, p.y, '#fbbf24', 22, 1.6); }
            if (event.type === 'ObjectCreated') { const p = posOf((event.data || {}).objectId); if (p) st.waves.push({ x: p.x, y: p.y, r: 0.2, max: 2.8, life: 1, color: '#5eead4' }); }
          }
        };
        const renderObjects = () => {
          const cards = (st.objects || []).map(o => {
            const team = prop(o, 'team'); const color = teamColors(team);
            const props = Object.entries(o.properties || {}).filter(([k]) => k.toLowerCase() !== 'team').map(([k, v]) => k + ' = ' + fmt(v)).join('\n');
            const cmds = (o.commands || []).map(k => '<button data-id="' + o.id + '" data-key="' + k + '">▸ ' + k + '</button>').join('');
            return '<div class="unit" style="border-left-color:' + color + '"><b>' + o.id + '</b> <span class="meta">' + o.type + ' · ' + (team || '—') + (o.destroyed ? ' · <span class="err">уничтожен</span>' : '') + '</span><pre>' + (props || '—') + '</pre>' + (cmds ? '<div class="cmds">' + cmds + '</div>' : '') + '</div>';
          }).join('');
          $('objects').innerHTML = cards || '<div class="meta">— живых объектов нет —</div>';
        };
        const sendCommand = async (key, id, args, tag) => {
          try {
            const result = await post(api + '/matches/' + encodeURIComponent(st.matchId) + '/commands', { key, objectId: id, arguments: args || {}, idempotencyKey: (tag || 'ui') + '-' + crypto.randomUUID() });
            log('команда ' + key + ' → ' + id + ': принята, seq=' + result.sequence, true);
            poll();
          } catch (e) { log('команда ' + key + ': ' + e.message, false); }
        };
        const canvas = $('view'); const ctx = canvas.getContext('2d');
        const resize = () => { const dpr = window.devicePixelRatio || 1; const r = canvas.getBoundingClientRect(); canvas.width = Math.max(1, Math.round(r.width * dpr)); canvas.height = Math.max(1, Math.round(r.height * dpr)); ctx.setTransform(dpr, 0, 0, dpr, 0, 0); };
        const bounds = () => {
          let minX = -8, minY = -8, maxX = 8, maxY = 8;
          for (const o of st.objects) { const p = vec(prop(o, 'Position')); if (!p || o.destroyed) continue; minX = Math.min(minX, p.x); maxX = Math.max(maxX, p.x); minY = Math.min(minY, p.y); maxY = Math.max(maxY, p.y); }
          const px = Math.max(4, (maxX - minX) * 0.15), py = Math.max(4, (maxY - minY) * 0.15);
          const target = { minX: minX - px, minY: minY - py, maxX: maxX + px, maxY: maxY + py };
          if (!st.view) { st.view = { ...target }; return st.view; }
          const k = 0.14; for (const key of ['minX', 'minY', 'maxX', 'maxY']) st.view[key] += (target[key] - st.view[key]) * k;
          return st.view;
        };
        const draw = () => {
          const w = canvas.clientWidth, h = canvas.clientHeight; ctx.clearRect(0, 0, w, h);
          const bg = ctx.createRadialGradient(w * 0.5, h * 0.45, 20, w * 0.5, h * 0.5, Math.max(w, h) * 0.7); bg.addColorStop(0, '#0c1a31'); bg.addColorStop(1, '#040914'); ctx.fillStyle = bg; ctx.fillRect(0, 0, w, h);
          const b = bounds(); const pad = 44;
          const scale = Math.max(8, Math.min((w - pad * 2) / (b.maxX - b.minX), (h - pad * 2) / (b.maxY - b.minY)));
          const cx = w / 2, cy = h / 2, mx = (b.minX + b.maxX) / 2, my = (b.minY + b.maxY) / 2;
          const toScreen = (x, y) => [cx + (x - mx) * scale, cy - (y - my) * scale];
          // сетка
          const step = Math.max(1, Math.round((b.maxX - b.minX) / 10));
          ctx.strokeStyle = 'rgba(94, 234, 212, 0.06)'; ctx.lineWidth = 1;
          for (let gx = Math.floor(b.minX / step) * step; gx <= b.maxX; gx += step) { const [sx] = toScreen(gx, b.minY); ctx.beginPath(); ctx.moveTo(sx, 0); ctx.lineTo(sx, h); ctx.stroke(); }
          for (let gy = Math.floor(b.minY / step) * step; gy <= b.maxY; gy += step) { const [, sy] = toScreen(b.minX, gy); ctx.beginPath(); ctx.moveTo(0, sy); ctx.lineTo(w, sy); ctx.stroke(); }
          const alpha = Math.min(1, (performance.now() - st.lastAt) / 130);
          for (const id in st.trails) {
            const tr = st.trails[id]; if (tr.length < 2) continue;
            const o = st.objects.find(x => x.id === id); ctx.strokeStyle = teamColors(o ? prop(o, 'team') : null) + '55'; ctx.lineWidth = 1.8; ctx.beginPath();
            tr.forEach((p, i) => { const [sx, sy] = toScreen(p.x, p.y); if (i === 0) ctx.moveTo(sx, sy); else ctx.lineTo(sx, sy); }); ctx.stroke();
          }
          for (const o of st.objects) {
            if (o.destroyed) continue;
            const cur = vec(prop(o, 'Position')); if (!cur) continue;
            const before = st.prev[o.id] || cur; const gx = before.x + (cur.x - before.x) * alpha, gy = before.y + (cur.y - before.y) * alpha;
            const [sx, sy] = toScreen(gx, gy); const color = teamColors(prop(o, 'team'));
            const vel = vec(prop(o, 'Velocity')); const dir = vec(prop(o, 'Direction')) || vel;
            const heading = angle(prop(o, 'Angle')) ?? (dir && (dir.x || dir.y) ? Math.atan2(dir.y, dir.x) : 0);
            ctx.fillStyle = color + '1f'; ctx.beginPath(); ctx.arc(sx, sy, 18, 0, Math.PI * 2); ctx.fill();
            if (vel && (vel.x || vel.y)) { const [vx, vy] = toScreen(gx + vel.x, gy + vel.y); ctx.strokeStyle = color + '88'; ctx.setLineDash([3, 3]); ctx.lineWidth = 1.2; ctx.beginPath(); ctx.moveTo(sx, sy); ctx.lineTo(vx, vy); ctx.stroke(); ctx.setLineDash([]); }
            ctx.save(); ctx.translate(sx, sy); ctx.rotate(-heading); ctx.shadowColor = color; ctx.shadowBlur = 14; ctx.fillStyle = color; ctx.strokeStyle = '#fff'; ctx.lineWidth = 1.4;
            ctx.beginPath(); ctx.moveTo(14, 0); ctx.lineTo(-8, -7); ctx.lineTo(-4, 0); ctx.lineTo(-8, 7); ctx.closePath(); ctx.fill(); ctx.stroke(); ctx.restore();
            let barY = sy - 22;
            for (const [key, tone] of [['Fuel', '#84cc16'], ['HP', '#fb7185'], ['Hp', '#fb7185'], ['Ammo', '#fbbf24']]) {
              const value = num(prop(o, key)); if (value === null) continue;
              const max = num(prop(o, 'Max' + key)) || Math.max(1, value); const pct = Math.max(0, Math.min(1, value / max));
              ctx.fillStyle = 'rgba(0,0,0,.55)'; ctx.fillRect(sx - 16, barY, 32, 3.5); ctx.fillStyle = tone; ctx.fillRect(sx - 16, barY, 32 * pct, 3.5); barY -= 5.5;
            }
            ctx.fillStyle = '#e7eefc'; ctx.font = '600 10px Consolas, monospace'; ctx.textAlign = 'center'; ctx.fillText(o.id, sx, sy + 29); ctx.textAlign = 'left';
          }
          for (let i = st.waves.length - 1; i >= 0; i -= 1) {
            const wv = st.waves[i]; wv.r += (wv.max - wv.r) * 0.16; wv.life -= 0.045;
            if (wv.life <= 0) { st.waves.splice(i, 1); continue; }
            const [sx, sy] = toScreen(wv.x, wv.y); ctx.globalAlpha = Math.max(0, wv.life); ctx.strokeStyle = wv.color; ctx.lineWidth = 2; ctx.beginPath(); ctx.arc(sx, sy, wv.r * scale, 0, Math.PI * 2); ctx.stroke(); ctx.globalAlpha = 1;
          }
          for (let i = st.particles.length - 1; i >= 0; i -= 1) {
            const p = st.particles[i]; p.x += p.vx; p.y += p.vy; p.life -= p.decay;
            if (p.life <= 0) { st.particles.splice(i, 1); continue; }
            const [sx, sy] = toScreen(p.x, p.y); ctx.globalAlpha = Math.max(0, p.life); ctx.fillStyle = p.color; ctx.beginPath(); ctx.arc(sx, sy, p.size, 0, Math.PI * 2); ctx.fill(); ctx.globalAlpha = 1;
          }
          requestAnimationFrame(draw);
        };
        window.addEventListener('resize', resize);
        window.addEventListener('DOMContentLoaded', () => {
          resize(); draw(); loadMatches();
          $('tabs').addEventListener('click', (e) => { const b = e.target.closest('button.tab'); if (b) selectMatch(b.dataset.id); });
          $('objects').addEventListener('click', (e) => { const b = e.target.closest('button[data-key]'); if (b) sendCommand(b.dataset.key, b.dataset.id, {}); });
          $('send').onclick = () => {
            let args = {};
            try { args = JSON.parse($('argText').value || '{}'); } catch (e) { log('JSON аргументов: ' + e.message, false); return; }
            sendCommand($('cmdKey').value.trim(), $('cmdObject').value.trim(), args, 'form');
          };
          $('btnPlay').onclick = async () => { try { await post(api + '/matches/' + encodeURIComponent(st.matchId) + '/simulation/start?intervalMs=250'); log('тики запущены', true); poll(); } catch (e) { log(e.message, false); } };
          $('btnStop').onclick = async () => { try { await post(api + '/matches/' + encodeURIComponent(st.matchId) + '/simulation/stop'); log('тики остановлены', true); poll(); } catch (e) { log(e.message, false); } };
          $('btnStep').onclick = async () => { try { await post(api + '/matches/' + encodeURIComponent(st.matchId) + '/tick'); poll(); } catch (e) { log(e.message, false); } };
          $('btnRestart').onclick = async () => { try { await post(api + '/matches/' + encodeURIComponent(st.matchId) + '/restart'); log('матч перезапущен', true); poll(); } catch (e) { log(e.message, false); } };
          setInterval(poll, 130);
        });
        """;

    public static readonly string HtmlPortal = Build();

    private static string Build()
    {
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html><html lang='ru'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width, initial-scale=1'>");
        html.AppendLine("<title>AdaptiveGame — серверная арена</title><style>").Append(Css).AppendLine("</style></head><body>");
        html.AppendLine("""
            <header>
              <div class="brand"><span class="dot"></span>AdaptiveGame <small>сервер матчей</small></div>
              <div id="tabs" class="tabs"></div>
              <nav><a href="/admin">Панель сервера</a></nav>
            </header>
            <main>
              <aside class="side">
                <section class="card">
                  <h2>Состояние</h2>
                  <div class="pills">
                    <span class="pill">статус <b id="sStatus">—</b></span>
                    <span class="pill">тик <b id="sTick">0</b></span>
                    <span class="pill">seq <b id="sSeq">0</b></span>
                    <span class="pill">очередь <b id="sQueue">0</b></span>
                    <span class="pill">тики <b id="sAuto">off</b></span>
                    <span class="pill">воркер <b id="sPlace">—</b></span>
                  </div>
                  <div class="hint">Игра идёт по тикам: «Запустить тики» двигает объекты и тратит топливо автоматически, команды объектов выполняются в очереди. Обезвредьте соперника (HP = 0) — команда победит.</div>
                  <div class="btnrow">
                    <button id="btnPlay" class="primary">Запустить тики</button>
                    <button id="btnStop">Остановить тики</button>
                    <button id="btnStep">+1 тик</button>
                    <button id="btnRestart">Перезапуск</button>
                  </div>
                </section>
                <section class="card">
                  <h2>Команда в матч</h2>
                  <div class="cmdform">
                    <input id="cmdKey" value="Fire" placeholder="capability">
                    <input id="cmdObject" value="red" placeholder="объект">
                    <textarea id="argText" spellcheck="false" placeholder="аргументы JSON">{}</textarea>
                    <button id="send" class="primary">Отправить</button>
                  </div>
                </section>
                <section class="card"><h2>Объекты</h2><div id="objects">—</div></section>
                <section class="card"><h2>Лента событий</h2><div id="feed" class="feed">—</div></section>
              </aside>
              <section class="stage"><canvas id="view"></canvas><div id="hud" class="hud"></div><div id="banner"></div><div class="legend"><span>◆ объекты DSL</span><span>— шлейф</span><span>▭ ресурсы</span></div></section>
            </main>
            """);
        html.AppendLine("<script>").Append(Script).AppendLine("</script></body></html>");
        return html.ToString();
    }
}
