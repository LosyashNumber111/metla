/* Метла — сайт-эмуляция Windows 7 */
'use strict';
(function () {
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const html = document.documentElement;
  const store = {
    get(k, d) { try { const v = localStorage.getItem('m7-' + k); return v == null ? d : v; } catch (e) { return d; } },
    set(k, v) { try { localStorage.setItem('m7-' + k, v); } catch (e) {} },
  };
  let EN = html.lang === 'en';
  const L = (ru, en) => (EN ? en : ru);
  const esc = s => String(s).replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  const T = (ru, en) => `<span data-ru="${esc(ru)}" data-en="${esc(en)}">${EN ? en : ru}</span>`;
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const ICON_PNG = { 'i-comp': 'computer', 'i-bin': 'trash-empty', 'i-binf': 'trash-full', 'i-folder': 'folder', 'i-note': 'text', 'i-txt': 'text',
    'i-doc': 'document', 'i-exe': 'exe', 'i-img': 'image', 'i-calc': 'calculator', 'i-mines': 'mines', 'i-video': 'video', 'i-paint': 'paint', 'i-cmd': 'terminal',
    'i-cp': 'control-panel', 'i-pers': 'personalize', 'i-dl': 'download', 'i-globe': 'internet', 'i-drive': 'drive', 'i-sysdrive': 'drive',
    'i-dvd': 'dvd', 'i-help': 'help', 'i-run': 'run', 'i-printer': 'printer', 'i-music': 'music', 'i-shield': 'security', 'i-user': 'user' };
  const ico = (id, cls) => ICON_PNG[id] ? `<img src="icons/${ICON_PNG[id]}.png" alt=""${cls ? ` class="${cls}"` : ''}>` : id === 'metla'
    ? `<img src="img/icon.png" alt=""${cls ? ` class="${cls}"` : ''}>`
    : `<svg viewBox="0 0 48 48"${cls ? ` class="${cls}"` : ''}><use href="#${id}"/></svg>`;
  const el = (tag, cls, h) => { const e = document.createElement(tag); if (cls) e.className = cls; if (h != null) e.innerHTML = h; return e; };
  const fmtSize = mb => mb < 1024 ? `${Math.round(mb)} ${L('МБ', 'MB')}` : `${(mb / 1024).toFixed(1).replace('.', EN ? '.' : ',')} ${L('ГБ', 'GB')}`;
  const fmtG = g => EN ? `${g} GB` : `${String(g).replace('.', ',')} ГБ`;

  /* ── перевод */
  function applyLang(root) {
    root = root || document;
    $$('[data-en]', root).forEach(e => {
      if (e.dataset.ru == null) e.dataset.ru = e.innerHTML;
      e.innerHTML = EN ? e.dataset.en : e.dataset.ru;
    });
    [['Ph', 'placeholder'], ['Tt', 'title']].forEach(([k, a]) => {
      $$(`[data-en-${k.toLowerCase()}]`, root).forEach(e => {
        if (e.dataset['ru' + k] == null) e.dataset['ru' + k] = e.getAttribute(a) || '';
        e.setAttribute(a, EN ? e.dataset['en' + k] : e.dataset['ru' + k]);
      });
    });
  }
  const langHooks = [];
  function setLang(en) {
    EN = !!en; html.lang = EN ? 'en' : 'ru'; store.set('lang', html.lang);
    applyLang(document);
    document.title = L('Метла — очистка и защита диска для Windows', 'Metla — disk cleanup and protection for Windows');
    syncBtns();
    langHooks.forEach(f => { try { f(); } catch (e) { console.error(e); } });
  }
  function setTheme(t) { html.dataset.theme = t; store.set('theme', t); syncBtns();  }
  const toggleTheme = () => setTheme(html.dataset.theme === 'dark' ? 'light' : 'dark');
  function syncBtns() {
    const d = html.dataset.theme === 'dark';
    $('#t-theme').textContent = d ? '☀' : '☾';
    $('#t-lang').textContent = EN ? 'EN' : 'RU';
  }

  /* ── звуки (синтез, без файлов) */
  const S = {
    ctx: null, m: null, on: store.get('snd', '1') === '1', vol: +store.get('vol', '0.6'),
    init() {
      if (this.ctx) { if (this.ctx.state === 'suspended') this.ctx.resume(); return; }
      const C = window.AudioContext || window.webkitAudioContext; if (!C) return;
      try { this.ctx = new C(); this.m = this.ctx.createGain(); this.m.gain.value = this.vol; this.m.connect(this.ctx.destination); this.decode(); } catch (e) {}
    },
    ok() { return this.on && this.ctx; },
    // звуки — записи с Freesound.org (лицензия CC0), авторы в CREDITS.txt
    files: { click: 'click', crt: 'crt', chime: 'chime', ding: 'ding', beep: 'beep', pop: 'pop', crumple: 'crumple', hdd: 'hdd', crtoff: 'crtoff', sw: 'switch' },
    raw: {}, buf: {},
    preload() { Object.entries(this.files).forEach(([k, f]) => { this.raw[k] = fetch('snd/' + f + '.mp3').then(r => r.ok ? r.arrayBuffer() : null).catch(() => null); }); },
    decode() { Object.keys(this.files).forEach(k => this.raw[k].then(a => a && this.ctx.decodeAudioData(a)).then(b => { if (b) this.buf[k] = b; }).catch(() => {})); },
    play(k, o) {
      o = o || {}; if (!this.ok() || !this.buf[k]) return;
      const c = this.ctx, s = c.createBufferSource(), g = c.createGain();
      s.buffer = this.buf[k]; s.playbackRate.value = o.rate || 1; g.gain.value = o.vol == null ? 1 : o.vol;
      s.connect(g); g.connect(this.m); s.start(c.currentTime + (o.at || 0), 0, o.dur);
    },
    tone() {}, noise() {},
    chime() { this.play('chime', { vol: .8 }); },
    shut() { this.play('chime', { rate: .8, vol: .7 }); },
    ding() { this.play('ding', { vol: .55 }); },
    err() { this.play('beep', { vol: .45 }); },
    click() { this.play('click', { vol: .8 }); },
    pop() { this.play('pop', { vol: .5 }); },
    crumple() { this.play('crumple', { vol: .8, dur: 1.4 }); },
    degauss() { this.play('crt'); },
    hdd() { this.play('hdd', { vol: .55 }); },
  };

  S.preload();

  /* ═══════════ 3D-сцена */
  const world = $('#world'), scaler = $('#scaler'), intro = $('#intro');
  const P = 1000; let rx = -13, ry = -4, K = 1;
  let state = 'off', bootTok = 0;

  const NORM = { front: [0, 0, 1], back: [0, 0, -1], right: [1, 0, 0], left: [-1, 0, 0], top: [0, -1, 0], bottom: [0, 1, 0] };
  const shadeFaces = [];
  let screenLevel = 0;
  const SCR = [0, -232, 60];
  function updateLight() {
    const M = [-.75, -.45, .48], ml = Math.hypot(M[0], M[1], M[2]);
    shadeFaces.forEach(f => {
      const [nx, ny, nz] = f._n, [cx, cy, cz] = f._c;
      const dx = SCR[0] - cx, dy = SCR[1] - cy, dz = SCR[2] - cz, d = Math.hypot(dx, dy, dz) || 1;
      const sc = screenLevel * Math.min(1, 260 / d) * Math.max(0, (nx * dx + ny * dy + nz * dz) / d);
      const moon = .15 * Math.max(0, (nx * M[0] + ny * M[1] + nz * M[2]) / ml);
      const br = Math.min(1, .05 + moon + sc * .9);
      f._sh.style.backgroundColor = `rgba(3,5,10,${(.95 * (1 - br)).toFixed(3)})`;
    });
    $$('.spill', world).forEach(x => { x.style.opacity = screenLevel; });
    const g = $('#roomglow'); if (g) g.style.opacity = screenLevel;
  }
  function setScreen(v) { screenLevel = v; updateLight(); }
  function cub(w, h, d, cls, x, y, z, extra) {
    const o = el('div', 'obj ' + cls);
    o.style.transform = `translate3d(${x}px,${y}px,${z}px) ${extra || ''}`;
    [['front', w, h, `translateZ(${d / 2}px)`], ['back', w, h, `rotateY(180deg) translateZ(${d / 2}px)`],
     ['right', d, h, `rotateY(90deg) translateZ(${w / 2}px)`], ['left', d, h, `rotateY(-90deg) translateZ(${w / 2}px)`],
     ['top', w, d, `rotateX(90deg) translateZ(${h / 2}px)`], ['bottom', w, d, `rotateX(-90deg) translateZ(${h / 2}px)`]]
      .forEach(([n, fw, fh, tr]) => {
        const f = el('div', 'face f-' + n);
        f.style.cssText = `width:${fw}px;height:${fh}px;margin:${-fh / 2}px 0 0 ${-fw / 2}px;transform:${tr}`;
        f._n = NORM[n]; f._c = [x, y, z]; o.appendChild(f); o['f' + n] = f;
      });
    world.appendChild(o); return o;
  }
  const LAYERS = () => `<div class="layer l-bios"></div>
    <div class="layer l-start"><div class="bl"><i></i><i></i><i></i><i></i><svg viewBox="-6 0 106 100"><use href="#winlogo"/></svg></div><div class="tx">${T('Запуск Windows', 'Starting Windows')}</div><div class="cp">© Метла</div></div>
    <div class="layer l-blue l-welcome"><div class="mid"><span class="spin"></span>${T('Добро пожаловать', 'Welcome')}</div><div class="brandline">Windows 7 · Метла Edition</div></div>
    <div class="layer l-blue l-shut"><div class="mid"><span class="spin"></span><span class="msg"></span></div><div class="brandline">Windows 7 · Метла Edition</div></div>
    <div class="layer l-blue l-lock"><div class="user"><div class="frame"><img src="img/icon.png" alt=""></div><div class="uname">${T('Гость', 'Guest')}</div><div class="lockmsg"></div><button class="ubtn" type="button">➜ ${T('Войти', 'Log on')}</button></div><div class="brandline">Windows 7 · Метла Edition</div></div>
    <div class="layer l-black" style="background:#000"><div class="offmsg">${T('Компьютер выключен. Щёлкните или нажмите любую клавишу, чтобы включить.', 'The computer is off. Click or press any key to turn it on.')}</div></div>`;
  function layer(root, name) { $$('.layer', root).forEach(l => l.classList.toggle('on', l.classList.contains('l-' + name))); return $('.l-' + name, root); }

  function buildScene() {
    const shd = (x, z, w, d, a, b) => `<div class="shd" style="left:${x - w / 2 + 900}px;top:${z - d / 2 + 500}px;width:${w}px;height:${d}px;background:rgba(0,0,0,${a});filter:blur(${b}px)"></div>`;
    const desk = cub(1800, 44, 1000, 'wood', 0, 22, 0);
    desk.ftop.innerHTML = '<div class="desk-light"></div>'
      + shd(0, -60, 340, 250, .45, 22) + shd(0, 6, 215, 185, .65, 6) + shd(385, -70, 160, 388, .65, 5)
      + shd(-20, 262, 432, 150, .55, 8) + shd(278, 266, 54, 80, .55, 5) + shd(-352, 185, 88, 92, .55, 4)
      + '<div class="spill" style="left:400px;top:330px;width:1000px;height:700px"></div>';
    cub(200, 14, 170, 'beige', 0, -7, 6);
    cub(110, 28, 90, 'beige', 0, -27, -4);
    cub(330, 270, 190, 'beige', 0, -212, -117).ftop.innerHTML = '<div class="grill" style="left:50px;right:50px;top:40px;height:60px"></div>';
    cub(220, 170, 70, 'beige', 0, -208, -240);
    const bez = cub(440, 360, 44, 'beige', 0, -216, 0);
    bez.ffront.innerHTML = `<div class="screen off" id="screen"><div class="crt">${LAYERS()}</div></div><div class="brand">МЕТЛА</div>
      <div class="grill" style="left:150px;right:150px;bottom:22px;height:8px"></div><span class="led mled" id="mled"></span><div class="mbtn" id="mbtn"></div>`;
    const tw = cub(150, 390, 380, 'beige', 385, -195, -70);
    tw.ffront.innerHTML = `<div class="bay" style="top:26px"></div><div class="bay" style="top:66px"></div><div class="floppy" style="top:114px"></div>
      <div class="pbtn pulse" id="pbtn" style="top:166px"><svg viewBox="0 0 24 24" width="1em" height="1em" style="vertical-align:-2px"><path d="M12 3v8M6.3 6.6a8 8 0 1 0 11.4 0" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"/></svg></div><span class="led" id="pled" style="left:50px;top:226px"></span><span class="led amber blink" id="hled" style="left:92px;top:226px"></span>
      <div class="sticker" style="top:256px">Метла<br>inside</div><div class="sticker y" style="top:256px">Designed for<br>Windows 7</div>
      <div class="grill" style="left:20px;right:20px;top:310px;height:60px"></div>`;
    tw.fleft.innerHTML = '<div class="grill" style="left:130px;right:130px;top:140px;height:90px"></div>';
    cub(420, 16, 140, 'beige', -20, -8, 250, 'rotateX(3deg)').ftop.innerHTML = '<div class="keys"></div>';
    cub(46, 16, 72, 'beige', 275, -8, 255);
    cub(80, 3, 84, 'dark3', -360, -1.5, 190, 'rotateY(18deg)').ftop.innerHTML =
      '<div style="position:absolute;left:10px;right:10px;top:4px;height:42px;background:#f3f0e6;font:bold 9px/1.3 Verdana;color:#234;padding:4px">METLA 2.0<br>disk 1/1</div><div style="position:absolute;left:24px;right:24px;bottom:4px;height:22px;background:#b9bfc7"></div>';
    $$('.obj:not(.wood) .face', world).forEach(f => { const sh = el('div', 'sh'); f.appendChild(sh); f._sh = sh; shadeFaces.push(f); });
  }
  function fitScene() { K = Math.min(1, innerWidth / 1250, innerHeight / 800); scaler.style.transform = `scale(${K})`; }
  function worldNormal() { updateLight(rx, ry); world.style.transform = `translateY(-35px) translateZ(150px) rotateX(${rx}deg) rotateY(${ry}deg) translate3d(0px,232px,0px)`; }
  const zoomS = () => Math.max(innerWidth / (372 * K), innerHeight / (272 * K)) * 1.08;
  // шрифт экрана в мониторе подгоняем так, чтобы после наезда он совпал с полноэкранным (16px)
  function fitCrtFont() { $('#screen .crt').style.fontSize = (16 / (K * zoomS())) + 'px'; }
  function crtFx(on, dur) {
    const fx = $('#crtfx'), k = K * zoomS();
    fx.style.background = `repeating-linear-gradient(rgba(0,0,0,.18) 0 ${k}px, transparent ${k}px ${3 * k}px)`;
    fx.style.boxShadow = `inset 0 0 ${40 * k}px rgba(0,0,0,.75)`;
    fx.style.transition = 'none'; fx.style.opacity = on ? '0' : '1'; void fx.offsetWidth;
    fx.style.transition = `opacity ${dur}ms ease`; fx.style.opacity = on ? '1' : '0';
  }
  function worldZoom() {
    updateLight(0, 0);
    const s = zoomS();
    world.style.transform = `translateY(0px) translateZ(${P * (1 - 1 / s)}px) rotateX(0deg) rotateY(0deg) translate3d(0px,232px,-22px)`;
  }
  function setHint(ru, en) { $('#hint').innerHTML = ru ? T(ru, en) : ''; }
  const leds = on => ['#mled', '#pled', '#hled'].forEach(s => $(s).classList.toggle('on', on));

  let biosOut = null;
  async function bios(scr, tok) {
    const b = layer(scr, 'bios'); b.innerHTML = '<div class="ey">METLA<br>Energy Saver</div>';
    const out = el('div'); b.appendChild(out); biosOut = out;
    const add = s => { out.insertAdjacentHTML('beforeend', s + '\n'); };
    add(`<b>Metla Modular BIOS v7.07</b>, ${L('© 2026 Метла', '© 2026 Metla')}`);
    add(L('Процессор : Метла Duo @ 7,00 ГГц', 'CPU : Metla Duo @ 7.00 GHz')); add('');
    const mem = el('span'); out.appendChild(mem); add('');
    for (let i = 0; i <= 20; i++) {
      if (tok !== bootTok) return;
      mem.textContent = L('Тест памяти : ', 'Memory Test : ') + Math.round(8388608 * i / 20).toLocaleString(EN ? 'en-US' : 'ru-RU') + ' KB' + (i === 20 ? ' OK' : '');
      await sleep(40);
    }
    const lines = [L('Обнаружение IDE-дисков...', 'Detecting IDE drives...'), '  Primary Master   : METLA SSD 512GB',
      L('  Primary Slave    : Нет', '  Primary Slave    : None'), L('  Secondary Master : DVD-RW (внутри блин)', '  Secondary Master : DVD-RW (pancake inside)'), '',
      L('Обнаружен мусор на диске C:... вызываем Метлу', 'Junk detected on drive C:... calling Metla'), '', L('Нажмите <b>DEL</b> для входа в SETUP', 'Press <b>DEL</b> to enter SETUP')];
    for (const s of lines) { if (tok !== bootTok) return; add(s); await sleep(220); }
    await sleep(800);
  }

  async function powerOn() {
    if (state !== 'off') return;
    state = 'boot'; const tok = ++bootTok;
    S.init(); S.play('sw');
    $('#pbtn').classList.remove('pulse'); $('#pwr').hidden = true;
    $('#pled').classList.add('on'); $('#hled').classList.add('on');
    setHint('Загрузка…', 'Booting…');
    await sleep(350); if (tok !== bootTok) return;
    S.degauss(); S.hdd(7);
    const scr = $('#screen'); scr.classList.remove('off'); void scr.offsetWidth; scr.classList.add('on'); $('#mled').classList.add('on'); world.classList.add('lit'); setScreen(.45);
    await bios(scr, tok); if (tok !== bootTok) return;
    const st = layer(scr, 'start'); setScreen(.2); st.classList.remove('join'); await sleep(1500); if (tok !== bootTok) return;
    st.classList.add('join'); await sleep(2100); if (tok !== bootTok) return;
    fitCrtFont(); layer(scr, 'welcome'); setScreen(1); setHint('', ''); await sleep(250);
    world.classList.add('zoom'); scaler.style.transition = 'top 1.7s cubic-bezier(.55,0,.25,1)'; scaler.style.top = '50%'; worldZoom();
    await sleep(1700); if (tok !== bootTok) return;
    enterDesktop(false);
  }

  async function bootFull() {
    state = 'boot'; const tok = ++bootTok; S.init();
    closeStart(); closeMenus(); closePops();
    const scr = $('#scr'); scr.classList.remove('off'); scr.style.transition = 'none'; scr.style.opacity = '1'; scr.classList.add('on');
    $('#crtfx').style.opacity = '0'; $('#os').hidden = true; $('#bootskip').hidden = false;
    layer(scr, 'black'); await sleep(700); if (tok !== bootTok) return;
    const st = layer(scr, 'start'); st.classList.remove('go'); void st.offsetWidth; st.classList.add('go');
    S.play('hdd', { vol: .35 });
    await sleep(6400); if (tok !== bootTok) return;
    layer(scr, 'black'); await sleep(500); if (tok !== bootTok) return;
    enterDesktop(false);
  }
  let deskInit = false, deskStarted = false;
  async function enterDesktop(quick) {
    state = 'desk'; bootTok++;
    S.init();
    const scr = $('#scr');
    scr.style.transition = 'none'; scr.style.opacity = '1'; scr.classList.add('on'); layer(scr, 'welcome');
    $('#crtfx').style.opacity = '0'; $('#bootskip').hidden = true; scr.classList.remove('off');
    $('#os').hidden = false; if (!deskInit) initDesktop();
    await sleep(quick ? 900 : 1900);
    scr.style.transition = 'opacity .8s ease'; scr.style.opacity = '0'; S.chime();
    await sleep(820);
    scr.classList.remove('on'); scr.style.transition = ''; scr.style.opacity = '';
    if (!deskStarted) { deskStarted = true; afterLogin(); }
  }
  function skipIntro() { if (state === 'off' || state === 'boot') enterDesktop(true); }

  function backToScene() {
    intro.hidden = false; intro.classList.remove('fade');
  }
  async function shutdown(mode) {
    closeStart(); closeMenus(); closePops();
    const scr = $('#scr');
    if (mode === 'lock' || mode === 'logoff') {
      if (mode === 'logoff') W.slice().forEach(w => close(w, true));
      scr.classList.add('on'); const lk = layer(scr, 'lock'); S.pop();
      $('.lockmsg', lk).innerHTML = mode === 'lock' ? T('Заблокировано', 'Locked') : '';
      $('.ubtn', lk).onclick = async () => { S.init(); layer(scr, 'welcome'); await sleep(900); scr.classList.remove('on'); S.chime(); };
      return;
    }
    if (mode === 'sleep') {
      scr.classList.add('on'); layer(scr, 'black');
      const wake = () => { scr.classList.remove('on'); S.pop(); scr.removeEventListener('pointerdown', wake); document.removeEventListener('keydown', wake); };
      setTimeout(() => { scr.addEventListener('pointerdown', wake); document.addEventListener('keydown', wake); }, 500);
      return;
    }
    state = 'shut';
    scr.classList.add('on'); const sh = layer(scr, 'shut');
    $('.msg', sh).innerHTML = mode === 'restart' ? T('Перезагрузка…', 'Restarting…') : T('Завершение работы…', 'Shutting down…');
    S.shut(); hideVenik();
    await sleep(2300);
    W.slice().forEach(w => close(w, true));
    $('#os').hidden = true;
    layer(scr, 'black'); S.play('crtoff');
    if (mode === 'restart') { await sleep(1000); bootFull(); return; }
    state = 'off'; scr.classList.add('off');
    const on = () => { scr.removeEventListener('pointerdown', on); document.removeEventListener('keydown', on); bootFull(); };
    setTimeout(() => { scr.addEventListener('pointerdown', on); document.addEventListener('keydown', on); }, 700);
  }

  /* ═══════════ данные: файловая система и корзина */
  const README = [
`Привет! Это рабочий стол Метлы.

Здесь всё почти настоящее:
• окна можно таскать, разворачивать, прилеплять к краям экрана и трясти;
• в «Пуске» работает поиск, в трее — язык, тема, звук и часы;
• Блокнот сохраняет файлы, Калькулятор считает, в Мины можно проиграть;
• командная строка знает больше, чем говорит команда help.

А сама Метла — настоящая программа для Windows 10/11:
очистка диска, дубликаты, давно забытые программы и
дополнительная проверка на вирусы поверх Защитника.

Скачать: значок «Скачать Метлу» на рабочем столе.

P.S. Говорят, здесь спрятано несколько секретов.
Один помнят все, кто играл на приставке: ↑ ↑ ↓ ↓ ← → ← → B A`,
`Hi! This is Metla's desktop.

Almost everything here is real:
• drag windows, maximize them, snap them to screen edges and shake them;
• Start menu search works, the tray has language, theme, sound and a clock;
• Notepad saves files, Calculator calculates, you can lose at Mines;
• the command prompt knows more than the help command tells.

Metla itself is a real program for Windows 10/11:
disk cleanup, duplicates, long-forgotten programs and
an extra virus check on top of Windows Defender.

Download: the “Download Metla” icon on the desktop.

P.S. Rumor has it there are a few secrets here.
Everyone who played consoles remembers one: ↑ ↑ ↓ ↓ ← → ← → B A`];

  const FS = { kids: {
    'C:': { drive: true, os: true, label: ['Локальный диск', 'Local Disk'], total: 237, free: 1.2, kids: {
      'Windows': { kids: {
        'System32': { sys: true, kids: { 'hal.dll': { f: 1 }, 'ntoskrnl.exe': { f: 1 },
          'НЕ_УДАЛЯТЬ.txt': { f: 1, en: 'DO_NOT_DELETE.txt', txt: ['Серьёзно. Не удаляйте System32.\nДаже если очень хочется.', 'Seriously. Do not delete System32.\nEven if you really want to.'] } } },
        'Temp': { kids: { '~DF3A71.tmp': { f: 1 }, '~DF9C02.tmp': { f: 1 }, 'мусор_2009.tmp': { f: 1, en: 'junk_2009.tmp' } } },
        'notepad.exe': { f: 1, app: 'notepad' } } },
      'Program Files': { kids: {
        'Метла': { en: 'Metla', kids: { 'Metla.exe': { f: 1, app: 'metla' }, 'README.txt': { f: 1, doc: 'readme' }, 'Metla-Setup.zip': { f: 1, dl: 1 } } },
        'Internet Explorer': { kids: { 'iexplore.exe': { f: 1, app: 'ie' } } },
        'Игры': { en: 'Games', kids: { 'Мины.exe': { f: 1, en: 'Mines.exe', app: 'mines' } } } } },
      'Пользователи': { en: 'Users', kids: { 'Гость': { en: 'Guest', kids: {
        'Документы': { en: 'Documents', kids: { 'Курсовая_ФИНАЛ_v3.doc': { f: 1, en: 'Thesis_FINAL_v3.doc' },
          'Список дел.txt': { f: 1, en: 'To-do list.txt', txt: ['1. Скачать Метлу\n2. Почистить диск\n3. Пойти погулять — место на диске уже есть', '1. Download Metla\n2. Clean the disk\n3. Go for a walk — there is free space now'] } } },
        'Изображения': { en: 'Pictures', kids: { 'clean.png': { f: 1, img: 'img/clean.png' }, 'analyze.png': { f: 1, img: 'img/analyze.png' }, 'programs.png': { f: 1, img: 'img/programs.png' }, 'protect.png': { f: 1, img: 'img/protect.png' } } },
        'Загрузки': { en: 'Downloads', kids: { 'Metla-Setup.zip': { f: 1, dl: 1 }, 'скачать_оперативку.exe': { f: 1, en: 'download_more_ram.exe', ram: 1 } } } } } } } } },
    'D:': { drive: true, label: ['Игры', 'Games'], total: 931, free: 12.5, kids: {
      'Steam': { kids: { 'Игра, в которую я не играю': { en: 'A game I never play', kids: {} } } },
      'Сохранения (не трогать!)': { en: 'Saves (do not touch!)', kids: {} } } },
    'E:': { dvd: true, label: ['DVD-дисковод', 'DVD Drive'] },
  } };
  const BIN = [
    { n: 'Отчёт_финал_финал2_ТОЧНО_ФИНАЛ.docx', en: 'Report_final_final2_REALLY_FINAL.docx', icon: 'i-doc', joke: ['Это уже седьмая «окончательная» версия. Восьмая точно будет последней.', 'This is the seventh “final” version. The eighth will definitely be the last.'] },
    { n: 'Мотивация на понедельник.txt', en: 'Monday motivation.txt', icon: 'i-txt', txt: ['', ''] },
    { n: 'Пятничный деплой.exe', en: 'Friday deploy.exe', icon: 'i-exe', joke: ['Запускать пятничный деплой? Нет. Никогда. Ни за что.', 'Run the Friday deploy? No. Never. No way.'] },
    { n: 'Новогодние обещания.txt', en: 'New Year resolutions.txt', icon: 'i-txt', txt: ['1. Бегать по утрам\n2. Выучить английский\n3. Почистить диск C:\n\nВыполнено: 1 из 3 (спасибо Метле)', '1. Run every morning\n2. Learn a language\n3. Clean up drive C:\n\nDone: 1 of 3 (thanks, Metla)'] },
    { n: 'Старые пароли.txt', en: 'Old passwords.txt', icon: 'i-txt', txt: ['Здесь пусто.\nХранить пароли в текстовом файле — плохая идея. Даже в корзине.', 'Nothing here.\nKeeping passwords in a text file is a bad idea. Even in the Recycle Bin.'] },
  ];
  const nodeAt = arr => { let n = FS; for (const p of arr) { n = n && n.kids && n.kids[p]; } return n; };
  const dn = (name, n) => (EN && n && n.en ? n.en : name);
  function nodeIcon(name, n) {
    if (n.drive) return n.os ? 'i-sysdrive' : 'i-drive'; if (n.dvd) return 'i-dvd'; if (n.kids) return 'i-folder';
    if (n.app) return APPS[n.app].icon;
    const ext = (name.split('.').pop() || '').toLowerCase();
    return { txt: 'i-txt', doc: 'i-doc', docx: 'i-doc', png: 'i-img', zip: 'i-dl', exe: 'i-exe', dll: 'i-exe', tmp: 'i-txt' }[ext] || 'i-txt';
  }

  /* ═══════════ программы */
  const APPS = {
    metla: { t: ['Метла', 'Metla'], d: ['Почистить диск и скачать установщик', 'Clean the disk and get the installer'], icon: 'metla', w: 1000, h: 660, center: true, make: mkMetla },
    computer: { t: ['Компьютер', 'Computer'], icon: 'i-comp', w: 780, h: 480, make: (w, a) => mkExplorer(w, a) },
    bin: { t: ['Корзина', 'Recycle Bin'], icon: 'i-bin', w: 720, h: 440, make: w => mkExplorer(w, 'bin') },
    docs: { t: ['Документы', 'Documents'], icon: 'i-folder', w: 720, h: 440, make: w => mkExplorer(w, { path: ['C:', 'Пользователи', 'Гость', 'Документы'] }) },
    notepad: { t: ['Блокнот', 'Notepad'], icon: 'i-note', w: 580, h: 420, multi: true, make: mkNotepad },
    calc: { t: ['Калькулятор', 'Calculator'], icon: 'i-calc', w: 300, h: 380, make: mkCalc },
    mines: { t: ['Мины', 'Mines'], icon: 'i-mines', w: 300, make: mkMines, kw: 'сапёр minesweeper игры games' },
    paint: { t: ['Рисовалка', 'Paint'], icon: 'i-paint', w: 820, h: 580, make: mkPaint },
    cmd: { t: ['Командная строка', 'Command Prompt'], icon: 'i-cmd', w: 680, h: 400, multi: true, make: mkCmd, kw: 'cmd консоль console' },
    ie: { t: ['Интернет', 'Internet'], icon: 'i-globe', w: 820, h: 560, make: mkIE, kw: 'internet explorer браузер browser' },
    viewer: { t: ['Просмотр фотографий', 'Photo Viewer'], icon: 'i-img', w: 840, h: 600, make: mkViewer, kw: 'картинки изображения pictures' },
    cp: { t: ['Панель управления', 'Control Panel'], icon: 'i-cp', w: 780, h: 480, make: mkCP, kw: 'настройки settings' },
    pers: { t: ['Персонализация', 'Personalization'], icon: 'i-pers', w: 640, h: 560, make: mkPers, kw: 'тема фон обои theme wallpaper' },
    sys: { t: ['Система', 'System'], icon: 'i-comp', w: 580, h: 470, make: mkSys, kw: 'winver о системе about' },
    downloads: { t: ['Центр загрузок', 'Download center'], icon: 'i-dl', w: 640, h: 470, make: mkDownloads, kw: 'скачать download android mac linux windows' },
    defrag: { t: ['Дефрагментация диска', 'Disk Defragmenter'], icon: 'i-drive', w: 620, h: 470, make: mkDefrag, kw: 'дефрагментатор defrag' },
    video: { t: ['Трейлер Метлы', 'Metla trailer'], icon: 'i-video', w: 900, h: 560, make: mkVideo, kw: 'видео video trailer трейлер' },
    run: { t: ['Выполнить', 'Run'], icon: 'i-run', w: 420, noMax: true, noRz: true, make: mkRun },
  };

  /* ═══════════ оконный менеджер */
  let Z = 10, wseq = 0, active = null; const W = [];
  let TINT = store.get('tint', '');
  function openApp(id, arg) {
    const a = APPS[id]; if (!a) return null;
    if (!a.multi) {
      const ex = W.find(w => w.app === id);
      if (ex) { restore(ex); focus(ex); if (arg !== undefined && ex.reopen) ex.reopen(arg); return ex; }
    }
    const w = createWin({ app: id, title: a.t, icon: a.icon, w: a.w, h: a.h, noMax: a.noMax, noRz: a.noRz, center: a.center });
    a.make(w, arg); applyLang(w.el); renderTasks(); return w;
  }
  function createWin(o) {
    const e = el('div', 'win' + (TINT ? ' tinted' : ''));
    const w = { id: ++wseq, app: o.app, el: e, title: o.title, icon: o.icon, min: false, dlg: !!o.dlg, noMax: !!o.noMax };
    e.innerHTML = `<div class="tb">${ico(o.icon, 'ico')}<span class="t"></span><div class="caps">
      <button type="button" class="mn" data-en-tt="Minimize" title="Свернуть">–</button><button type="button" class="mx" data-en-tt="Maximize" title="Развернуть"${o.noMax ? ' disabled' : ''}>□</button><button type="button" class="x" data-en-tt="Close" title="Закрыть">✕</button></div></div>
      <div class="pre"></div><div class="body"></div>${o.noRz ? '' : '<div class="rz"></div><div class="rzr"></div><div class="rzb"></div>'}`;
    w.pre = $('.pre', e); w.body = $('.body', e);
    w.setTitle = (ru, en) => { w.title = [ru, en]; $('.t', e).innerHTML = T(esc(ru), esc(en)); renderTasks(); };
    w.titleText = () => L(w.title[0], w.title[1]);
    w.setIcon = id => { if (w.icon === id) return; w.icon = id; $('.tb .ico', e).outerHTML = ico(id, 'ico'); renderTasks(); };
    $('.t', e).innerHTML = T(esc(o.title[0]), esc(o.title[1]));
    const vw = innerWidth, vh = innerHeight - 40;
    const ww = Math.min(o.w || 600, vw - 16), hh = o.h ? Math.min(o.h, vh - 16) : 0;
    e.style.width = ww + 'px'; if (hh) e.style.height = hh + 'px';
    const n = W.filter(x => !x.dlg).length;
    let x = o.center ? (vw - ww) / 2 : 90 + (n % 7) * 28, y = o.center ? Math.max(8, (vh - hh) / 2.4) : 30 + (n % 7) * 26;
    if (x + ww > vw) x = Math.max(0, vw - ww - 8); if (y + hh > vh) y = Math.max(0, vh - hh - 8);
    e.style.left = x + 'px'; e.style.top = y + 'px';
    if (vw < 760 && !o.dlg && !o.noMax) e.classList.add('max');
    $('#wins').appendChild(e); W.push(w);
    applyLang(e); bindWin(w); focus(w);
    return w;
  }
  function bindWin(w) {
    const e = w.el, tb = $('.tb', e);
    e.addEventListener('pointerdown', () => { if (active !== w) focus(w); });
    $('.mn', e).onclick = () => minimize(w);
    $('.mx', e).onclick = () => toggleMax(w);
    $('.x', e).onclick = () => close(w);
    tb.addEventListener('dblclick', ev => { if (!ev.target.closest('.caps')) toggleMax(w); });
    tb.addEventListener('contextmenu', ev => {
      ev.preventDefault(); ev.stopPropagation(); const mx = e.classList.contains('max');
      menu([{ t: L('Восстановить', 'Restore'), dis: !mx, f: () => toggleMax(w) }, { t: L('Свернуть', 'Minimize'), f: () => minimize(w) },
        { t: L('Развернуть', 'Maximize'), dis: w.noMax || mx, f: () => toggleMax(w) }, '-', { t: L('Закрыть', 'Close'), b: true, k: 'Alt+F4', f: () => close(w) }], ev.clientX, ev.clientY);
    });
    tb.addEventListener('pointerdown', ev => {
      if (ev.target.closest('.caps') || ev.button !== 0) return;
      let sx = ev.clientX, sy = ev.clientY, ox = e.offsetLeft, oy = e.offsetTop, moved = false, zone = null;
      let lastX = null, sdir = 0, turnX = ev.clientX, turns = [], shook = false;
      tb.setPointerCapture(ev.pointerId);
      const mv = m => {
        if (!moved && Math.abs(m.clientX - sx) + Math.abs(m.clientY - sy) < 4) return;
        if (!moved) {
          moved = true; e.classList.add('drag');
          if (e.classList.contains('max') || w.snapped) {
            e.classList.remove('max');
            if (w.snapped) { e.style.width = w.prev.w; e.style.height = w.prev.h; w.snapped = false; }
            ox = m.clientX - e.offsetWidth / 2; oy = 0; sx = m.clientX; sy = m.clientY;
          }
        }
        e.style.left = (ox + m.clientX - sx) + 'px'; e.style.top = Math.max(0, oy + m.clientY - sy) + 'px';
        zone = w.noMax ? null : (m.clientY <= 4 ? 'max' : m.clientX <= 4 ? 'left' : m.clientX >= innerWidth - 5 ? 'right' : null);
        showSnap(zone);
        if (lastX != null) {
          const dir = Math.sign(m.clientX - lastX);
          if (dir && dir !== sdir) { if (Math.abs(m.clientX - turnX) > 20) { turns.push(m.timeStamp); turnX = m.clientX; } sdir = dir; }
        }
        lastX = m.clientX; turns = turns.filter(t => m.timeStamp - t < 900);
        if (turns.length >= 5 && !shook) { shook = true; aeroShake(w); }
      };
      const up = () => {
        tb.removeEventListener('pointermove', mv); tb.removeEventListener('pointerup', up); tb.removeEventListener('pointercancel', up);
        e.classList.remove('drag'); showSnap(null);
        if (moved && zone) applySnap(w, zone);
      };
      tb.addEventListener('pointermove', mv); tb.addEventListener('pointerup', up); tb.addEventListener('pointercancel', up);
    });
    [['.rz', 1, 1], ['.rzr', 1, 0], ['.rzb', 0, 1]].forEach(([s, fx, fy]) => {
      const h = $(s, e); if (!h) return;
      h.addEventListener('pointerdown', ev => {
        ev.stopPropagation(); focus(w); h.setPointerCapture(ev.pointerId);
        const sx = ev.clientX, sy = ev.clientY, sw = e.offsetWidth, sh = e.offsetHeight; e.classList.add('drag');
        const mv = m => { if (fx) e.style.width = Math.max(240, sw + m.clientX - sx) + 'px'; if (fy) e.style.height = Math.max(140, sh + m.clientY - sy) + 'px'; };
        const up = () => { h.removeEventListener('pointermove', mv); h.removeEventListener('pointerup', up); e.classList.remove('drag'); };
        h.addEventListener('pointermove', mv); h.addEventListener('pointerup', up);
      });
    });
  }
  function showSnap(z) {
    const s = $('#snap'); if (!z) { s.style.display = 'none'; return; }
    const H = innerHeight - 40, r = z === 'max' ? [0, 0, innerWidth, H] : z === 'left' ? [0, 0, innerWidth / 2, H] : [innerWidth / 2, 0, innerWidth / 2, H];
    s.style.display = 'block'; Object.assign(s.style, { left: r[0] + 6 + 'px', top: r[1] + 6 + 'px', width: r[2] - 12 + 'px', height: r[3] - 12 + 'px' });
  }
  function applySnap(w, z) {
    if (z === 'max') { w.el.classList.add('max'); return; }
    w.prev = { w: w.el.style.width, h: w.el.style.height }; w.snapped = true;
    Object.assign(w.el.style, { left: (z === 'left' ? 0 : innerWidth / 2) + 'px', top: '0px', width: innerWidth / 2 + 'px', height: innerHeight - 40 + 'px' });
  }
  const topWin = () => W.filter(x => !x.min).sort((a, b) => b.el.style.zIndex - a.el.style.zIndex)[0];
  function focus(w) { if (!w) return; active = w; W.forEach(x => x.el.classList.toggle('inactive', x !== w)); w.el.style.zIndex = ++Z; renderTasks(); }
  function unfocusAll() { active = null; W.forEach(x => x.el.classList.add('inactive')); renderTasks(); }
  function minimize(w) {
    w.min = true; w.el.classList.add('min');
    if (active === w) { const t = topWin(); if (t) focus(t); else unfocusAll(); } else renderTasks();
  }
  function restore(w) { if (w.min) { w.min = false; w.el.classList.remove('min'); } }
  function toggleMax(w) { if (!w.noMax) w.el.classList.toggle('max'); }
  function close(w, force) {
    if (!force && w.beforeClose && w.beforeClose() === false) return;
    const i = W.indexOf(w); if (i < 0) return; W.splice(i, 1);
    try { if (w.onclose) w.onclose(); } catch (e) { console.error(e); }
    w.el.classList.add('closing'); setTimeout(() => w.el.remove(), 200);
    if (active === w) { active = null; const t = topWin(); if (t) focus(t); }
    renderTasks();
  }
  function aeroShake(w) {
    const others = W.filter(x => x !== w && !x.min);
    if (others.length) { others.forEach(minimize); focus(w); venikSay(L('Встряхнули — и всё лишнее убралось. Метла делает так же, только с файлами.', 'Shake it — and the clutter is gone. Metla does the same, only with files.')); }
    else venikSay(L('Трясти окно можно, но сворачивать больше нечего', 'You can shake it, but there is nothing left to minimize'));
  }
  let minimizedByDesk = [];
  function showDesktop() {
    const vis = W.filter(x => !x.min);
    if (vis.length) { minimizedByDesk = vis; vis.forEach(minimize); }
    else { minimizedByDesk.forEach(w => { if (W.includes(w)) restore(w); }); const t = topWin(); if (t) focus(t); minimizedByDesk = []; }
  }

  /* ── сообщения */
  function msg(text, o) {
    o = o || {};
    const w = createWin({ app: 'dlg', title: [o.title || 'Windows', o.title || 'Windows'], icon: o.ico || 'i-help', w: o.w || 420, noMax: true, noRz: true, dlg: true });
    const icon = o.icon || 'info';
    w.body.innerHTML = `<div class="dlg"><div class="msg"><span class="big-i ${icon}">${icon === 'info' ? 'i' : icon === 'err' ? '✕' : icon === 'q' ? '?' : ''}</span><div class="mtx" style="white-space:pre-wrap;flex:1"></div></div><div class="btns"></div></div>`;
    const mtx = $('.mtx', w.body); if (o.html) mtx.innerHTML = o.html; else mtx.textContent = text;
    (o.buttons || [[L('ОК', 'OK'), null, true]]).forEach(([t, f, def]) => {
      const b = el('button', 'btn' + (def ? ' def' : ''), esc(t)); b.type = 'button';
      b.onclick = () => { close(w, true); if (f) f(); };
      $('.btns', w.body).appendChild(b);
    });
    w.el.style.left = Math.max(0, (innerWidth - w.el.offsetWidth) / 2) + 'px';
    w.el.style.top = Math.max(0, (innerHeight - 40 - w.el.offsetHeight) / 2.4) + 'px';
    (icon === 'err' || icon === 'warn') ? S.err() : S.ding();
    setTimeout(() => { const d = $('.btn.def', w.body); if (d) d.focus(); }, 50);
    renderTasks(); return w;
  }

  /* ── меню */
  let menus = [];
  function menu(items, x, y, o) {
    o = o || {};
    if (!o.parent) closeMenus();
    const m = el('div', 'menu');
    items.forEach(it => {
      if (it === '-') { m.appendChild(el('div', 'msep')); return; }
      const d = el('div', 'mi' + (it.sub ? ' sub' : '') + (it.chk ? ' chk' : '') + (it.dot ? ' dot' : '') + (it.dis ? ' dis' : ''),
        (it.b ? '<b>' : '') + esc(it.t) + (it.b ? '</b>' : '') + (it.k ? `<span class="k">${esc(it.k)}</span>` : ''));
      d.addEventListener('mouseenter', () => {
        closeAfter(m);
        if (it.sub && !it.dis) { d.classList.add('open'); const r = d.getBoundingClientRect(); const s = menu(it.sub, r.right - 2, r.top - 3, { parent: m }); s._owner = d; }
      });
      d.addEventListener('click', ev => {
        ev.stopPropagation(); if (it.dis) return;
        if (it.sub) { d.dispatchEvent(new Event('mouseenter')); return; }
        closeMenus(); if (it.f) it.f();
      });
      m.appendChild(d);
    });
    m.addEventListener('contextmenu', ev => ev.preventDefault());
    ($('#os').hidden ? document.body : $('#os')).appendChild(m);
    const mw = m.offsetWidth, mh = m.offsetHeight;
    if (o.up) y -= mh;
    if (x + mw > innerWidth - 2) x = o.parent ? x - mw - o.parent.offsetWidth + 4 : innerWidth - mw - 2;
    if (y + mh > innerHeight - 2) y = innerHeight - mh - 2;
    m.style.left = Math.max(0, x) + 'px'; m.style.top = Math.max(0, y) + 'px';
    menus.push(m); return m;
  }
  function closeAfter(m) { const i = menus.indexOf(m); menus.splice(i + 1).forEach(x => { if (x._owner) x._owner.classList.remove('open'); x.remove(); }); }
  function closeMenus() { menus.forEach(m => { if (m._onclose) m._onclose(); m.remove(); }); menus = []; }
  function menubar(w, defs) {
    $$('.menubar > span', w.body).forEach(sp => sp.addEventListener('click', ev => {
      ev.stopPropagation(); const r = sp.getBoundingClientRect();
      const m = menu(defs[sp.dataset.m](), r.left, r.bottom); sp.classList.add('open'); m._onclose = () => sp.classList.remove('open');
    }));
  }

  /* ═══════════ рабочий стол: значки */
  const ICONS = [
    { id: 'computer', app: 'computer' }, { id: 'bin', app: 'bin' }, { id: 'metla', app: 'metla' },
    { id: 'dl', t: ['Скачать Метлу', 'Download Metla'], icon: 'i-dl', act: () => openApp('downloads') },
    { id: 'trailer', app: 'video' },
    { id: 'readme', t: ['Прочти меня.txt', 'Read me.txt'], icon: 'i-txt', act: () => openApp('notepad', { doc: 'readme' }) },
    { id: 'ie', app: 'ie' }, { id: 'mines', app: 'mines' }, { id: 'calc', app: 'calc' }, { id: 'paint', app: 'paint' },
    { id: 'cmd', app: 'cmd' }, { id: 'cp', app: 'cp' },
  ];
  let iconSeq = 0;
  const iconTitle = ic => ic.name ? esc(ic.name) : T(...(ic.t || APPS[ic.app].t));
  const iconPlain = ic => ic.name || L(...(ic.t || APPS[ic.app].t));
  const iconIco = ic => ico(ic.id === 'bin' ? (BIN.length ? 'i-binf' : 'i-bin') : (ic.icon || APPS[ic.app].icon));
  function makeIconEl(ic) { const d = el('div', 'dicon', iconIco(ic) + `<div class="lbl">${iconTitle(ic)}</div>`); bindIcon(d, ic); return d; }
  function refreshIcon(ic) { if (ic && ic.el) ic.el.innerHTML = iconIco(ic) + `<div class="lbl">${iconTitle(ic)}</div>`; }
  const binIcon = () => ICONS.find(i => i.id === 'bin');
  function addIcon(ic) { ICONS.push(ic); ic.placed = false; ic.el = makeIconEl(ic); $('#icons').appendChild(ic.el); layoutIcons(); }
  function cell() { const c = $('#os').classList; return c.contains('big') ? [108, 120] : c.contains('small') ? [80, 66] : [88, 92]; }
  function layoutIcons(force) {
    const [, ch] = cell(), rows = Math.max(1, Math.floor($('#icons').clientHeight / ch)), occ = new Set();
    if (!force) ICONS.forEach(ic => { if (ic.placed) occ.add(ic.c + ',' + ic.r); });
    ICONS.forEach(ic => {
      if (force || !ic.placed) { let k = 0; while (occ.has(Math.floor(k / rows) + ',' + (k % rows))) k++; ic.c = Math.floor(k / rows); ic.r = k % rows; occ.add(ic.c + ',' + ic.r); ic.placed = true; }
      place(ic);
    });
  }
  function place(ic) { const [cw, ch] = cell(); ic.el.style.left = ic.c * cw + 'px'; ic.el.style.top = ic.r * ch + 'px'; }
  function selIcons(list) { ICONS.forEach(i => i.el.classList.toggle('sel', list.includes(i))); }
  const selected = () => ICONS.filter(i => i.el.classList.contains('sel'));
  function openIcon(ic) { if (ic.act) ic.act(); else if (ic.app) openApp(ic.app, ic.arg); }
  function bindIcon(d, ic) {
    d.addEventListener('pointerdown', e => {
      if (e.target.closest('input')) return;
      if (e.button === 2) { if (!d.classList.contains('sel')) selIcons([ic]); return; }
      if (e.button !== 0) return;
      e.stopPropagation(); closeMenus(); closeStart(); closePops(); unfocusAll();
      if (e.ctrlKey) d.classList.toggle('sel'); else if (!d.classList.contains('sel')) selIcons([ic]);
      const sx = e.clientX, sy = e.clientY, ox = d.offsetLeft, oy = d.offsetTop; let mv = false;
      d.setPointerCapture(e.pointerId);
      const move = m => {
        const dx = m.clientX - sx, dy = m.clientY - sy;
        if (!mv && Math.hypot(dx, dy) < 6) return;
        mv = true; d.style.left = ox + dx + 'px'; d.style.top = oy + dy + 'px'; d.style.zIndex = 5; d.style.opacity = .75;
      };
      const up = m => {
        d.removeEventListener('pointermove', move); d.removeEventListener('pointerup', up); d.removeEventListener('pointercancel', up);
        d.style.zIndex = ''; d.style.opacity = '';
        if (!mv) { if (e.pointerType !== 'mouse') openIcon(ic); return; }
        const b = binIcon();
        if (b && b !== ic) {
          const r = b.el.getBoundingClientRect();
          if (m.clientX >= r.left && m.clientX <= r.right && m.clientY >= r.top && m.clientY <= r.bottom) { place(ic); deleteIcons([ic]); return; }
        }
        const [cw, ch] = cell(), box = $('#icons');
        const c = Math.min(Math.max(0, Math.floor(box.clientWidth / cw) - 1), Math.max(0, Math.round(d.offsetLeft / cw)));
        const r = Math.min(Math.max(0, Math.floor(box.clientHeight / ch) - 1), Math.max(0, Math.round(d.offsetTop / ch)));
        const other = ICONS.find(i => i !== ic && i.c === c && i.r === r);
        if (other) { other.c = ic.c; other.r = ic.r; place(other); }
        ic.c = c; ic.r = r; place(ic);
      };
      d.addEventListener('pointermove', move); d.addEventListener('pointerup', up); d.addEventListener('pointercancel', up);
    });
    d.addEventListener('dblclick', () => openIcon(ic));
    d.addEventListener('contextmenu', e => { e.preventDefault(); e.stopPropagation(); iconMenu(ic, e.clientX, e.clientY); });
  }
  function iconMenu(ic, x, y) {
    const sel = selected().length > 1 ? selected() : [ic];
    menu([{ t: L('Открыть', 'Open'), b: true, f: () => openIcon(ic) },
      ...(ic.id === 'bin' ? [{ t: L('Очистить корзину', 'Empty Recycle Bin'), dis: !BIN.length, f: emptyBin }] : []),
      ...(ic.id === 'metla' || ic.id === 'dl' ? [{ t: L('Скачать установщик', 'Download installer'), f: download }] : []),
      '-', { t: L('Удалить', 'Delete'), f: () => askDelete(sel) }, { t: L('Переименовать', 'Rename'), f: () => renameIcon(ic) },
      '-', { t: L('Свойства', 'Properties'), f: () => iconProps(ic) }], x, y);
  }
  function iconProps(ic) {
    if (ic.id === 'computer') return openApp('sys');
    if (ic.id === 'bin') return msg(L(`Корзина\n\nОбъектов: ${BIN.length}\nМаксимальный размер: сколько не жалко`, `Recycle Bin\n\nItems: ${BIN.length}\nMaximum size: as much as you don't mind`), { title: L('Свойства', 'Properties') });
    msg(L(`${iconPlain(ic)}\n\nТип: ${ic.app ? 'Ярлык программы' : 'Файл'}\nРазмер: 0 байт мусора\nСоздан: когда-то давно`, `${iconPlain(ic)}\n\nType: ${ic.app ? 'Program shortcut' : 'File'}\nSize: 0 bytes of junk\nCreated: a long time ago`), { title: L('Свойства', 'Properties') });
  }
  function renameIcon(ic) {
    const lbl = $('.lbl', ic.el); const old = iconPlain(ic);
    lbl.innerHTML = `<input class="ren" value="${esc(old)}">`; const i = $('input', lbl); i.focus(); i.select();
    let done = false;
    const fin = ok => { if (done) return; done = true; if (ok && i.value.trim()) ic.name = i.value.trim(); refreshIcon(ic); };
    i.addEventListener('keydown', e => { e.stopPropagation(); if (e.key === 'Enter') fin(true); if (e.key === 'Escape') fin(false); });
    i.addEventListener('blur', () => fin(true));
    i.addEventListener('pointerdown', e => e.stopPropagation());
  }
  function askDelete(list) {
    if (!list.length) return;
    const one = list.length === 1;
    msg(one ? L(`Переместить «${iconPlain(list[0])}» в корзину?`, `Move '${iconPlain(list[0])}' to the Recycle Bin?`) : L(`Переместить эти объекты (${list.length}) в корзину?`, `Move these ${list.length} items to the Recycle Bin?`),
      { icon: 'q', title: L('Удаление', 'Delete'), buttons: [[L('Да', 'Yes'), () => deleteIcons(list), true], [L('Нет', 'No')]] });
  }
  function deleteIcons(list) {
    let moved = 0;
    list.forEach(ic => {
      if (ic.id === 'metla' || ic.id === 'dl') return msg(L('Метла не может удалить сама себя. Это было бы слишком иронично.', 'Metla cannot delete itself. That would be too ironic.'), { icon: 'warn', title: L('Метла', 'Metla') });
      if (ic.id === 'computer') return msg(L('Компьютер удалить нельзя. Он вам ещё пригодится, чтобы скачать Метлу.', 'You cannot delete the Computer. You still need it to download Metla.'), { icon: 'warn' });
      if (ic.id === 'bin') return msg(L('Корзина не может выбросить сама себя. Мы пробовали.', 'The Recycle Bin cannot throw itself away. We tried.'), { icon: 'warn' });
      ic.el.remove(); ICONS.splice(ICONS.indexOf(ic), 1);
      BIN.push({ n: iconPlain(ic), icon: ic.icon || APPS[ic.app].icon, ic }); moved++;
    });
    if (moved) { S.crumple(); refreshAll(); }
  }
  function emptyBin() {
    if (!BIN.length) return;
    msg(L(`Вы действительно хотите безвозвратно удалить эти объекты (${BIN.length} шт.)?`, `Are you sure you want to permanently delete these ${BIN.length} items?`),
      { icon: 'warn', title: L('Удаление нескольких объектов', 'Delete Multiple Items'), buttons: [[L('Да', 'Yes'), () => { BIN.length = 0; S.crumple(); refreshAll(); }, true], [L('Нет', 'No')]] });
  }
  function restoreBin(i) {
    const b = BIN[i]; if (!b) return; BIN.splice(i, 1);
    if (b.from) b.from[b.n] = b.node;
    else if (b.ic) addIcon(b.ic);
    else addIcon({ id: 'r' + (++iconSeq), name: EN && b.en ? b.en : b.n, icon: b.icon,
      act: () => b.txt ? openApp('notepad', { name: L(b.n, b.en || b.n), text: L(b.txt[0], b.txt[1]) })
        : msg(b.joke ? L(b.joke[0], b.joke[1]) : L('Файл восстановлен, но открывать его страшно.', 'The file is restored, but it is scary to open.'), { icon: 'info' }) });
    S.pop(); refreshAll();
  }
  function refreshAll() { W.forEach(w => w.refresh && w.refresh()); refreshIcon(binIcon()); }
  function newIcon(kind) {
    const fold = kind === 'folder';
    const ic = { id: 'n' + (++iconSeq), t: fold ? ['Новая папка', 'New folder'] : ['Новый текстовый документ.txt', 'New Text Document.txt'], icon: fold ? 'i-folder' : 'i-txt', doc: '', node: { kids: {} } };
    ic.act = fold ? () => openApp('computer', { node: ic.node, name: iconPlain(ic) }) : () => openApp('notepad', { icon: ic });
    addIcon(ic); selIcons([ic]); renameIcon(ic);
  }
  let refreshes = [];
  function refreshDesk() {
    S.click(); const b = $('#icons'); b.style.opacity = 0; setTimeout(() => { b.style.opacity = ''; }, 140);
    const now = Date.now(); refreshes = refreshes.filter(t => now - t < 6000); refreshes.push(now);
    if (refreshes.length >= 5) { refreshes = []; venikSay(L('Много раз жать «Обновить» — древний ритуал. Он не помогает. Помогает Метла.', 'Mashing “Refresh” is an ancient ritual. It does not help. Metla does.')); }
  }
  function sortIcons(by) {
    const key = ic => by === 'type' ? (ic.icon || APPS[ic.app].icon) : iconPlain(ic);
    ICONS.sort((a, b) => key(a).localeCompare(key(b)));
    if (by === 'size') ICONS.sort(() => Math.random() - .5);
    if (by === 'date') ICONS.reverse();
    layoutIcons(true);
  }
  function iconSize(s) { const c = $('#os').classList; c.remove('big', 'small'); if (s !== 'mid') c.add(s); layoutIcons(true); }
  function deskMenu(x, y) {
    const c = $('#os').classList, sz = c.contains('big') ? 'big' : c.contains('small') ? 'small' : 'mid';
    menu([
      { t: L('Вид', 'View'), sub: [
        { t: L('Крупные значки', 'Large icons'), dot: sz === 'big', f: () => iconSize('big') },
        { t: L('Обычные значки', 'Medium icons'), dot: sz === 'mid', f: () => iconSize('mid') },
        { t: L('Мелкие значки', 'Small icons'), dot: sz === 'small', f: () => iconSize('small') }, '-',
        { t: L('Упорядочить значки автоматически', 'Auto arrange icons'), f: () => layoutIcons(true) },
        { t: L('Отображать значки рабочего стола', 'Show desktop icons'), chk: !$('#icons').hidden, f: () => { $('#icons').hidden = !$('#icons').hidden; } },
        { t: L('Отображать гаджеты', 'Show desktop gadgets'), chk: !$('#gadgets').hidden, f: () => { $('#gadgets').hidden = !$('#gadgets').hidden; } }] },
      { t: L('Сортировка', 'Sort by'), sub: [{ t: L('Имя', 'Name'), f: () => sortIcons('name') }, { t: L('Размер', 'Size'), f: () => sortIcons('size') },
        { t: L('Тип элемента', 'Item type'), f: () => sortIcons('type') }, { t: L('Дата изменения', 'Date modified'), f: () => sortIcons('date') }] },
      { t: L('Обновить', 'Refresh'), f: refreshDesk }, '-',
      { t: L('Вставить', 'Paste'), dis: true }, '-',
      { t: L('Создать', 'New'), sub: [{ t: L('Папку', 'Folder'), f: () => newIcon('folder') }, { t: L('Текстовый документ', 'Text Document'), f: () => newIcon('txt') }, '-',
        { t: L('Ярлык', 'Shortcut'), f: () => msg(L('Ярлык на что? На Метлу? Он уже есть', 'A shortcut to what? To Metla? It already exists')) }] }, '-',
      { t: L('Разрешение экрана', 'Screen resolution'), f: () => msg(L(`Разрешение экрана: ${innerWidth} × ${innerHeight}.\nВыглядит отлично. Менять ничего не нужно.`, `Screen resolution: ${innerWidth} × ${innerHeight}.\nLooks great. Nothing to change.`), { title: L('Разрешение экрана', 'Screen Resolution') }) },
      { t: L('Гаджеты', 'Gadgets'), f: () => { $('#gadgets').hidden = false; $$('.gadget').forEach(g => { g.hidden = false; }); } },
      { t: L('Персонализация', 'Personalize'), f: () => openApp('pers') }], x, y);
  }

  /* ═══════════ панель задач и «Пуск» */
  let PINNED = ['metla', 'computer', 'ie', 'cmd'];
  function renderTasks() {
    const box = $('#tasks'); if (!box) return;
    const groups = PINNED.slice(); W.forEach(w => { if (!groups.includes(w.app)) groups.push(w.app); });
    box.innerHTML = '';
    groups.forEach(app => {
      const ws = W.filter(w => w.app === app), a = APPS[app];
      const b = el('div', 'task' + (ws.length ? ' run' : '') + (ws.some(w => w === active && !w.min) ? ' act' : ''), ico(a ? a.icon : (ws[0] && ws[0].icon) || 'i-exe'));
      b.title = ws.length ? ws.map(w => w.titleText()).join('\n') : L(a.t[0], a.t[1]);
      b.onclick = () => {
        if (!ws.length) return openApp(app);
        if (ws.length === 1) { const w = ws[0]; if (w === active && !w.min) minimize(w); else { restore(w); focus(w); } return; }
        const nx = ws[(ws.indexOf(active) + 1) % ws.length]; restore(nx); focus(nx);
      };
      b.oncontextmenu = e => {
        e.preventDefault(); e.stopPropagation(); const r = b.getBoundingClientRect();
        menu([...ws.map(w => ({ t: w.titleText(), f: () => { restore(w); focus(w); } })), ...(ws.length ? ['-'] : []),
          ...(a ? [{ t: L(a.t[0], a.t[1]), b: true, f: () => (a.multi || !ws.length) ? openApp(app) : (restore(ws[0]), focus(ws[0])) },
            { t: PINNED.includes(app) ? L('Изъять программу из панели задач', 'Unpin this program from taskbar') : L('Закрепить программу в панели задач', 'Pin this program to taskbar'),
              f: () => { PINNED = PINNED.includes(app) ? PINNED.filter(x => x !== app) : PINNED.concat(app); renderTasks(); } }] : []),
          ...(ws.length ? [{ t: ws.length > 1 ? L('Закрыть все окна', 'Close all windows') : L('Закрыть окно', 'Close window'), f: () => ws.forEach(w => close(w)) }] : [])],
          r.left, r.top, { up: true });
      };
      box.appendChild(b);
    });
  }
  let stAll = false;
  const ST_PINNED = ['metla', 'downloads', 'video', 'defrag', 'notepad', 'calc', 'paint', 'mines', 'cmd', 'ie', 'viewer'];
  function buildStart() {
    const s = $('#start');
    const R = [['Гость', 'Guest', 'i-user', () => openApp('docs')], ['Документы', 'Documents', 'i-folder', () => openApp('docs')],
      ['Изображения', 'Pictures', 'i-img', () => openApp('viewer')],
      ['Музыка', 'Music', 'i-music', () => msg(L('Сейчас играет: «Тишина» (ремикс шума вентилятора).', 'Now playing: “Silence” (fan noise remix).'), { title: L('Музыка', 'Music') })],
      ['Игры', 'Games', 'i-mines', () => openApp('mines')], ['Компьютер', 'Computer', 'i-comp', () => openApp('computer')], '-',
      ['Панель управления', 'Control Panel', 'i-cp', () => openApp('cp')], ['Устройства и принтеры', 'Devices and Printers', 'i-printer', printerJoke],
      ['Программы по умолчанию', 'Default Programs', 'i-exe', () => msg(L('Программа по умолчанию для уборки: Метла.\nИзменить нельзя, да и не нужно.', 'Default program for cleaning: Metla.\nCannot be changed, and there is no need.'))],
      ['Справка и поддержка', 'Help and Support', 'i-help', () => openApp('metla', 'help')], '-', ['Выполнить...', 'Run...', 'i-run', () => openApp('run')]];
    s.innerHTML = `<div class="st-left"><div class="st-list"></div><div class="st-all"></div><div class="st-search"><input type="text" data-en-ph="Search programs and files" placeholder="Найти программы и файлы"></div></div>
      <div class="st-right"><div class="st-pic"><img src="img/icon.png" alt=""></div>
      ${R.map((r, i) => r === '-' ? '<div class="st-rsep"></div>' : `<div class="st-r" data-r="${i}">${T(r[0], r[1])}</div>`).join('')}
      <div class="st-shut"><button type="button" class="sd">${T('Завершение работы', 'Shut down')}</button><button type="button" class="sa">▶</button></div></div>`;
    const pic = $('.st-pic', s);
    $$('.st-r', s).forEach(d => {
      const r = R[+d.dataset.r];
      d.onclick = () => { closeStart(); r[3](); };
      d.onmouseenter = () => { pic.innerHTML = ico(r[2]); };
      d.onmouseleave = () => { pic.innerHTML = '<img src="img/icon.png" alt="">'; };
    });
    $('.st-all', s).onclick = () => { stAll = !stAll; renderStartList(''); };
    const inp = $('.st-search input', s);
    inp.addEventListener('input', () => renderStartList(inp.value));
    inp.addEventListener('keydown', e => { if (e.key === 'Enter') { const f = $('.st-item', s); if (f) f.click(); } if (e.key === 'Escape') closeStart(); });
    $('.st-list', s).addEventListener('click', e => {
      const it = e.target.closest('.st-item,[data-act]'); if (!it) return; closeStart();
      if (it.dataset.app) openApp(it.dataset.app);
      else if (it.dataset.run != null) { if (!runCommand(it.dataset.run)) msg(L(`Не удаётся найти «${it.dataset.run}».`, `Cannot find '${it.dataset.run}'.`), { icon: 'err' }); }
      else if (it.dataset.act) openApp('metla');
    });
    $('.sd', s).onclick = () => shutdown('shut');
    $('.sa', s).onclick = e => {
      const r = e.target.getBoundingClientRect();
      menu([{ t: L('Сменить пользователя', 'Switch user'), f: () => shutdown('lock') }, { t: L('Выйти из системы', 'Log off'), f: () => shutdown('logoff') },
        { t: L('Блокировать', 'Lock'), f: () => shutdown('lock') }, '-', { t: L('Перезагрузка', 'Restart'), f: () => shutdown('restart') },
        { t: L('Сон', 'Sleep'), f: () => shutdown('sleep') }, '-', { t: L('Установить обновления и завершить работу', 'Install updates and shut down'), f: () => updatePrank(true) }],
        r.right, r.top, { up: true });
    };
    applyLang(s);
  }
  function renderStartList(q) {
    const s = $('#start'), list = $('.st-list', s); q = (q || '').trim().toLowerCase();
    let ids;
    if (q) ids = Object.keys(APPS).filter(id => { const a = APPS[id]; return (a.t[0] + ' ' + a.t[1] + ' ' + id + ' ' + (a.kw || '')).toLowerCase().includes(q); });
    else ids = stAll ? Object.keys(APPS).sort((a, b) => L(...APPS[a].t).localeCompare(L(...APPS[b].t))) : ST_PINNED;
    list.innerHTML = ids.map((id, i) => {
      const a = APPS[id];
      return `<div class="st-item${stAll && !q ? ' small' : ''}${q && i === 0 ? ' hl' : ''}" data-app="${id}">${ico(a.icon)}<div>${T(a.t[0], a.t[1])}${!q && !stAll && a.d ? `<span class="d">${T(a.d[0], a.d[1])}</span>` : ''}</div></div>` + (id === 'metla' && !q && !stAll ? '<div class="st-sep"></div>' : '');
    }).join('') + (q ? `<div class="st-sep"></div><div class="st-item small" data-run="${esc(q)}">${ico('i-run')}<div>${T('Выполнить', 'Run')}: ${esc(q)}</div></div>` : '')
      + (q && !ids.length ? `<div class="pad">${T('Ничего не найдено.', 'No items match your search.')} <a data-act="metla">${T('Может, поискать Метлу?', 'Maybe look for Metla?')}</a></div>` : '');
    $('.st-all', s).innerHTML = stAll ? T('◂ Назад', '◂ Back') : T('▸ Все программы', '▸ All Programs');
  }
  let orbClicks = [];
  function toggleStart() {
    const s = $('#start');
    const now = Date.now(); orbClicks = orbClicks.filter(t => now - t < 3000); orbClicks.push(now);
    if (orbClicks.length >= 7) {
      orbClicks = []; closeStart(); const os = $('#os'); os.classList.remove('spin360'); void os.offsetWidth; os.classList.add('spin360');
      setTimeout(() => os.classList.remove('spin360'), 1500);
      venikSay(L('Уи-и-и! Вы нашли «бочку». Голова не кружится?', 'Wheee! You found the barrel roll. Dizzy yet?')); return;
    }
    if (s.classList.contains('on')) { closeStart(); return; }
    closeMenus(); closePops(); stAll = false; renderStartList(''); $('.st-search input', s).value = '';
    s.classList.add('on'); $('#orb').classList.add('on'); S.click();
    if (matchMedia('(pointer:fine)').matches) setTimeout(() => $('.st-search input', s).focus(), 30);
  }
  function closeStart() { const s = $('#start'); if (s) s.classList.remove('on'); const o = $('#orb'); if (o) o.classList.remove('on'); }

  /* ── трей */
  let popBtn = null;
  function pop(btn, h, width) {
    if (popBtn === btn) { closePops(); return null; }
    closePops(); const p = el('div', 'tpop', h); if (width) p.style.width = width + 'px';
    $('#os').appendChild(p); const r = btn.getBoundingClientRect(), pw = p.offsetWidth;
    p.style.left = Math.max(4, Math.min(innerWidth - pw - 4, r.left + r.width / 2 - pw / 2)) + 'px';
    popBtn = btn; return p;
  }
  function closePops() { $$('.tpop').forEach(p => p.remove()); popBtn = null; }
  let balloonT = 0;
  function balloon(title, text, onclick, icon) {
    const b = $('#balloon');
    b.innerHTML = `<button class="x" type="button">✕</button><b>${ico(icon || 'i-shield')}<span></span></b><div class="bt"></div>`;
    $('b span', b).textContent = title; $('.bt', b).textContent = text;
    b.classList.add('on'); S.pop();
    b.onclick = e => { b.classList.remove('on'); if (!e.target.closest('.x') && onclick) onclick(); };
    clearTimeout(balloonT); balloonT = setTimeout(() => b.classList.remove('on'), 9000);
  }
  function setSound(on) { S.on = on; store.set('snd', on ? '1' : '0'); updVolIcon(); if (on) { S.init(); S.pop(); } }
  function setVol(v) { S.vol = v; store.set('vol', v); if (S.m) S.m.gain.value = v; updVolIcon(); }
  function updVolIcon() { $('#t-vol img').src = S.on && S.vol > 0 ? 'icons/16/volume.png' : 'icons/16/volume-muted.png'; }
  function printerJoke() { msg(L('Принтер: замятие бумаги в лотке 2.\nЛотка 2 нет. Принтер об этом не знает.', 'Printer: paper jam in tray 2.\nThere is no tray 2. The printer does not know that.'), { icon: 'err', title: L('Устройства и принтеры', 'Devices and Printers') }); }
  function initTray() {
    $('#orb').onclick = toggleStart;
    $('#t-theme').onclick = toggleTheme;
    $('#t-lang').onclick = () => setLang(!EN);
    $('#t-desk').onclick = showDesktop;
    let peekT = 0;
    $('#t-desk').onmouseenter = () => { peekT = setTimeout(() => W.forEach(w => w.el.classList.add('peek')), 500); };
    $('#t-desk').onmouseleave = () => { clearTimeout(peekT); W.forEach(w => w.el.classList.remove('peek')); };
    $('#t-up').onclick = e => {
      const p = pop(e.currentTarget, `<div class="row" style="margin:0;gap:6px">${[['i-shield', 'av'], ['i-dl', 'upd'], ['i-drive', 'usb']].map(([i, k]) => `<button class="btn" type="button" data-k="${k}" style="min-width:0;padding:4px">${ico(i)}</button>`).join('')}</div>`); if (!p) return;
      p.onclick = ev => {
        const k = ev.target.closest('[data-k]'); if (!k) return; closePops();
        if (k.dataset.k === 'av') balloon(L('Метла: угроз не найдено', 'Metla: no threats found'), L('Найден 1 пользователь, который ещё не скачал Метлу. Исправить?', 'Found 1 user who has not downloaded Metla yet. Fix it?'), download);
        if (k.dataset.k === 'upd') updatePrank(false);
        if (k.dataset.k === 'usb') msg(L('Безопасное извлечение устройства: извлекать нечего. Разве что мусор.', 'Safely Remove Hardware: nothing to remove. Except the junk.'));
      };
    };
    $('#t-flag').onclick = e => {
      const p = pop(e.currentTarget, `<h5>${esc(L('Центр поддержки', 'Action Center'))}</h5>
        <div class="ac"><b>${esc(L('Метла не установлена', 'Metla is not installed'))}</b><div class="meta">${esc(L('Компьютер не защищён от мусора.', 'Your PC is not protected from junk.'))}</div><button class="btn" type="button" data-k="dl">${esc(L('Скачать Метлу', 'Download Metla'))}</button></div>
        <div class="ac"><b>${esc(L('Обновления Windows', 'Windows Update'))}</b><div class="meta">${esc(L('Доступно важных обновлений: 9000', 'Important updates available: 9000'))}</div><button class="btn" type="button" data-k="upd">${esc(L('Установить', 'Install'))}</button></div>
        <div class="ac"><b>${esc(L('Архивация', 'Backup'))}</b><div class="meta">${esc(L('Не настроена. И не нужно — Метла не удаляет ничего важного.', 'Not set up. And no need — Metla never deletes anything important.'))}</div></div>`, 290); if (!p) return;
      p.onclick = ev => { const k = ev.target.closest('[data-k]'); if (!k) return; closePops(); k.dataset.k === 'dl' ? download() : updatePrank(false); };
    };
    $('#t-net').onclick = e => {
      const nets = [['Метла_5G', 'Metla_5G', 1], ['Фургон_ФБР_№3', 'FBI_Surveillance_Van_3', 2], ['Сосед_не_подключайся', 'Neighbor_do_not_connect'], ['Бесплатный_WiFi_честно', 'Free_WiFi_honest'], ['Пароль_12345678', 'Password_12345678']];
      const p = pop(e.currentTarget, `<h5>${esc(L('Беспроводные сети', 'Wireless networks'))}</h5>` + nets.map((n, i) => `<div class="net-item" data-i="${i}"><span>${esc(L(n[0], n[1]))}</span><span class="meta" style="margin:0">${n[2] === 1 ? esc(L('Подключено', 'Connected')) : '▂▄▆'}</span></div>`).join(''), 260); if (!p) return;
      p.onclick = ev => {
        const it = ev.target.closest('[data-i]'); if (!it) return; closePops(); const n = nets[+it.dataset.i];
        if (n[2] === 1) msg(L('Подключено к «Метла_5G».\nСкорость: достаточная, чтобы скачать Метлу за 0,1 секунды.', 'Connected to “Metla_5G”.\nSpeed: enough to download Metla in 0.1 seconds.'), { title: L('Сеть', 'Network') });
        else if (n[2] === 2) msg(L('Подключение к фургону ФБР отклонено.\nОни вас и так видят', 'Connection to the FBI van refused.\nThey can see you anyway'), { icon: 'warn', title: L('Сеть', 'Network') });
        else msg(L(`Не удалось подключиться к «${n[0]}».\nСоседи опять сменили пароль.`, `Could not connect to “${n[1]}”.\nThe neighbors changed the password again.`), { icon: 'err', title: L('Сеть', 'Network') });
      };
    };
    $('#t-vol').onclick = e => {
      const p = pop(e.currentTarget, `<div style="display:flex;flex-direction:column;align-items:center;gap:8px"><input type="range" class="vol" min="0" max="100" value="${Math.round(S.vol * 100)}"><label><input type="checkbox" class="mute"${S.on ? '' : ' checked'}> ${esc(L('Выкл.', 'Mute'))}</label></div>`, 110); if (!p) return;
      $('.vol', p).oninput = ev => setVol(ev.target.value / 100);
      $('.vol', p).onchange = () => S.ding();
      $('.mute', p).onchange = ev => setSound(!ev.target.checked);
    };
    $('#clock').onclick = e => calPop(e.currentTarget);
  }
  function calPop(btn) {
    const now = new Date(); let m = now.getMonth(), y = now.getFullYear();
    const p = pop(btn, '', 250); if (!p) return;
    const draw = () => {
      const start = (new Date(y, m, 1).getDay() + 6) % 7, days = new Date(y, m + 1, 0).getDate(), prev = new Date(y, m, 0).getDate();
      const wd = EN ? ['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su'] : ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс'];
      let cells = '';
      for (let i = 0; i < 42; i++) {
        const n = i - start + 1;
        if (n < 1) cells += `<span class="o">${prev + n}</span>`;
        else if (n > days) cells += `<span class="o">${n - days}</span>`;
        else cells += `<span${n === now.getDate() && m === now.getMonth() && y === now.getFullYear() ? ' class="t"' : ''}>${n}</span>`;
      }
      p.innerHTML = `<div style="font:300 26px 'Segoe UI',sans-serif">${new Date().toLocaleTimeString(EN ? 'en-US' : 'ru-RU')}</div>
        <div class="meta" style="margin:0 0 8px">${now.toLocaleDateString(EN ? 'en-US' : 'ru-RU', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })}</div>
        <div class="row" style="justify-content:space-between"><button class="btn cp" type="button" style="min-width:0">◀</button><b style="font-weight:600">${new Date(y, m, 1).toLocaleDateString(EN ? 'en-US' : 'ru-RU', { month: 'long', year: 'numeric' })}</b><button class="btn cn" type="button" style="min-width:0">▶</button></div>
        <div class="cal">${wd.map(x => `<b>${x}</b>`).join('')}${cells}</div>`;
      $('.cp', p).onclick = () => { if (--m < 0) { m = 11; y--; } draw(); };
      $('.cn', p).onclick = () => { if (++m > 11) { m = 0; y++; } draw(); };
    };
    draw();
  }

  /* ── гаджеты, часы, мусорометр */
  let junk = 380, junkWarned = false;
  function updJunk() { if (!$('#junk')) return; $('#junk').textContent = fmtSize(junk); $('#junkbar').style.width = Math.min(100, 4 + junk / 60) + '%'; }
  function initGadgets() {
    $('#ticks').innerHTML = Array.from({ length: 12 }, (_, i) => `<line x1="50" y1="7" x2="50" y2="${i % 3 ? 11 : 14}" stroke="#555" stroke-width="${i % 3 ? 1.5 : 3}" transform="rotate(${i * 30} 50 50)"/>`).join('');
    $$('.gadget').forEach(g => {
      let tx = 0, ty = 0;
      g.addEventListener('pointerdown', e => {
        if (e.target.closest('button')) return; e.preventDefault(); g.setPointerCapture(e.pointerId);
        const sx = e.clientX - tx, sy = e.clientY - ty;
        const mv = m => { tx = m.clientX - sx; ty = m.clientY - sy; g.style.transform = `translate(${tx}px,${ty}px)`; };
        const up = () => { g.removeEventListener('pointermove', mv); g.removeEventListener('pointerup', up); };
        g.addEventListener('pointermove', mv); g.addEventListener('pointerup', up);
      });
      $('.gx', g).onclick = () => { g.hidden = true; };
    });
    updJunk();
  }
  function tick() {
    const d = new Date(), loc = EN ? 'en-US' : 'ru-RU';
    const c = $('#clock'); c.innerHTML = d.toLocaleTimeString(loc, { hour: '2-digit', minute: '2-digit' }) + '<br>' + d.toLocaleDateString(loc);
    c.title = d.toLocaleDateString(loc, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });
    $('#g-month').textContent = d.toLocaleDateString(loc, { month: 'long' });
    $('#g-day').textContent = d.getDate();
    $('#g-week').textContent = d.toLocaleDateString(loc, { weekday: 'long' });
    $('#hh').setAttribute('transform', `rotate(${(d.getHours() % 12) * 30 + d.getMinutes() / 2} 50 50)`);
    $('#mm').setAttribute('transform', `rotate(${d.getMinutes() * 6 + d.getSeconds() / 10} 50 50)`);
    $('#ss').setAttribute('transform', `rotate(${d.getSeconds() * 6} 50 50)`);
  }

  /* ── реплики в виде уведомлений трея */
  const JOKES = [
    ['Почему Метла никогда не опаздывает? Она летает строго по расписанию — каждое воскресенье в 12:00.', 'Why is Metla never late? It flies strictly on schedule — every Sunday at 12:00.'],
    ['Программист открыл папку Temp… и тихо закрыл. Некоторые вещи лучше доверить Метле.', 'A programmer opened the Temp folder… and quietly closed it. Some things are best left to Metla.'],
    ['— Сколько места занимает кэш браузера?\n— Да.', '— How much space does the browser cache take?\n— Yes.'],
    ['Корзина — единственное место, где мусор хранится аккуратнее, чем документы.', 'The Recycle Bin is the only place where junk is kept neater than documents.'],
    ['Купил диск на 1 ТБ. Через месяц: «На диске C: недостаточно места». Это не баг, это обновления.', 'Bought a 1 TB drive. A month later: “Low disk space on C:”. Not a bug — updates.'],
    ['DELETE FROM мусор WHERE нужный = false;\nВот так Метла думает.', 'DELETE FROM junk WHERE needed = false;\nThat is how Metla thinks.'],
    ['Шесть стадий очистки диска: отрицание, гнев, торг, «а вдруг пригодится», депрессия, Метла.', 'The six stages of disk cleanup: denial, anger, bargaining, “what if I need it”, depression, Metla.'],
    ['Мой компьютер такой старый, что его «Корзина» — это ведро под столом.', 'My computer is so old its Recycle Bin is the bucket under the desk.'],
  ];
  function venikSay(text) { balloon(L('Метла', 'Metla'), text, null, 'i-shield'); }
  function hideVenik() {}
  function joke() { const j = JOKES[Math.floor(Math.random() * JOKES.length)]; venikSay(L(j[0], j[1])); }

  /* ── эффекты и приколы */
  function download() {
    const a = document.createElement('a'); a.href = 'Metla-Setup.zip'; a.setAttribute('download', '');
    document.body.appendChild(a); a.click(); a.remove();
  }
  function rain(list, n) {
    list = ['#e2402a', '#f0c020', '#3f9a2c', '#2a7fd6', '#9a62d0', '#fff']; n = n || 50; const fx = $('#fx');
    for (let i = 0; i < n; i++) {
      const d = el('div', 'fall'); d.style.cssText = `width:${6 + Math.random() * 6}px;height:${8 + Math.random() * 8}px;background:${list[i % list.length]}`;
      d.style.left = Math.random() * 100 + 'vw'; d.style.animationDuration = 2.5 + Math.random() * 3 + 's'; d.style.animationDelay = Math.random() * 2 + 's';
      fx.appendChild(d); setTimeout(() => d.remove(), 8000);
    }
  }
  function party() {
    const os = $('#os'); os.classList.add('party'); rain(null, 90);
    S.play('chime', { rate: 1.5, vol: .7 }); S.play('pop', { at: .5 }); S.play('pop', { at: .8, rate: 1.3 });
    venikSay(L('Режим вечеринки! Вы знаете код', 'Party mode! You know the code'));
    setTimeout(() => os.classList.remove('party'), 9000);
  }
  function sweep() {
    const fx = $('#fx'), s = el('div', 'sweeper', '<svg viewBox="0 0 64 160" width="64" height="160"><rect x="29" y="0" width="6" height="98" rx="3" fill="#8a5a2b"/><path d="M18 94h28l13 62H5z" fill="#d9b44a" stroke="#a8862c"/><path d="M14 154l6-56M26 155l3-57M38 155l-3-57M50 154l-6-56" stroke="#b8952f"/><rect x="16" y="88" width="32" height="10" rx="3" fill="#a8382c"/></svg>'); fx.appendChild(s); S.play('crumple', { rate: .6, vol: .6 });
    let t = 0;
    const iv = setInterval(() => {
      const r = s.getBoundingClientRect();
      for (let i = 0; i < 4; i++) {
        const d = el('div', 'dust'); d.style.left = r.left + 30 + Math.random() * 60 + 'px'; d.style.top = r.bottom - 20 - Math.random() * 20 + 'px';
        d.style.setProperty('--dx', -Math.random() * 120 + 'px'); d.style.setProperty('--dy', -Math.random() * 80 + 'px');
        fx.appendChild(d); setTimeout(() => d.remove(), 1000);
      }
      if ((t += 80) > 2200) clearInterval(iv);
    }, 80);
    setTimeout(() => s.remove(), 2300);
    const freed = junk; junk = 0; updJunk();
    setTimeout(() => balloon(L('Подметено!', 'Swept!'), L(`Освобождено ${fmtSize(freed)}. На настоящем компьютере это делает Метла — щёлкните, чтобы скачать.`, `Freed ${fmtSize(freed)}. On a real PC, Metla does this — click to download.`), download, 'i-dl'), 1800);
  }
  async function bsod() {
    if (state !== 'desk') return;
    state = 'bsod'; closeStart(); closeMenus(); closePops(); hideVenik(); S.err();
    const b = $('#bsod'); b.classList.add('on');
    b.textContent = L(
`Обнаружена неполадка, и Windows была выключена, чтобы предотвратить повреждение компьютера.

METLA_SWEPT_TOO_HARD

Похоже, кто-то пытался удалить то, что удалять нельзя.
Метла так никогда не делает: она удаляет только мусор.

Если вы видите этот экран впервые, перезагрузите компьютер.
Если видите его снова — перестаньте удалять System32.

Технические сведения:

*** STOP: 0x0000M37A (0xDEADBEEF, 0x00000007, 0xC0FFEE00, 0x00000000)

***  metla.sys - Address 0x5EED5 base at 0x7777, DateStamp 2026

`,
`A problem has been detected and Windows has been shut down to prevent damage to your computer.

METLA_SWEPT_TOO_HARD

It looks like someone tried to delete something that must not be deleted.
Metla never does that: it only deletes junk.

If this is the first time you've seen this screen, restart your computer.
If you see it again — stop deleting System32.

Technical information:

*** STOP: 0x0000M37A (0xDEADBEEF, 0x00000007, 0xC0FFEE00, 0x00000000)

***  metla.sys - Address 0x5EED5 base at 0x7777, DateStamp 2026

`);
    const dump = document.createTextNode(''); b.appendChild(dump);
    for (let i = 0; i <= 100; i += 5) { dump.textContent = L('Создание дампа физической памяти: ', 'Dumping physical memory to disk: ') + i; await sleep(170); }
    dump.textContent += '\n' + L('Дамп памяти завершён. Метла подмела и его.', 'Physical memory dump complete. Metla swept it too.');
    await sleep(1600);
    b.classList.remove('on'); W.slice().forEach(w => close(w, true)); $('#os').hidden = true;
    bootFull();
  }
  async function updatePrank(thenShut) {
    closeStart(); closePops();
    const u = $('#upd'); u.className = 'on l-blue';
    u.innerHTML = `<div class="mid" style="flex-direction:column;gap:.4em"><div style="display:flex;align-items:center;gap:.6em"><span class="spin"></span><span>${esc(L('Настройка обновлений Windows', 'Configuring Windows updates'))}</span></div><div class="pc" style="font-size:.6em"></div><div style="font-size:.5em">${esc(L('Не выключайте компьютер.', 'Do not turn off your computer.'))}</div></div>`;
    const pc = $('.pc', u);
    for (let p = 0; p <= 99; p += Math.ceil(Math.random() * 6)) { pc.textContent = L(`Выполнено: ${p}%`, `${p}% complete`); await sleep(p > 25 && p < 35 ? 400 : 110); }
    pc.textContent = L('Выполнено: 99%. Почти готово… осталось от 5 минут до вечности', '99% complete. Almost there… 5 minutes to forever remaining'); await sleep(2600);
    pc.textContent = L('Выполнено: 100%', '100% complete'); await sleep(700);
    pc.textContent = L('Установлено обновлений: 1 из 9000. Остальные — в следующий раз', 'Installed 1 of 9000 updates. The rest — next time'); await sleep(2200);
    u.className = ''; u.innerHTML = '';
    if (thenShut) shutdown('shut');
    else venikSay(L('Обновление установлено! Теперь у вас на 0,0001% больше Windows.', 'Update installed! You now have 0.0001% more Windows.'));
  }

  /* ── заставка */
  let saverRun = false, saverStart = 0, saverRAF = 0, idleAt = Date.now();
  let saverOn = store.get('saver', '1') === '1', saverSec = +store.get('saverT', '120');
  function startSaver() {
    const c = $('#saver'); c.width = innerWidth; c.height = innerHeight; c.classList.add('on');
    saverRun = true; saverStart = Date.now();
    const ctx = c.getContext('2d'), st = [];
    const ns = r => ({ x: (Math.random() - .5) * 2, y: (Math.random() - .5) * 2, z: r ? Math.random() : 1, s: .004 + Math.random() * .006 });
    for (let i = 0; i < 260; i++) st.push(ns(true));
    ctx.fillStyle = '#000'; ctx.fillRect(0, 0, c.width, c.height);
    const draw = () => {
      if (!saverRun) return;
      ctx.fillStyle = 'rgba(0,0,0,.4)'; ctx.fillRect(0, 0, c.width, c.height);
      const cx = c.width / 2, cy = c.height / 2;
      st.forEach((p, i) => {
        p.z -= p.s; if (p.z <= .02) { st[i] = p = ns(false); }
        const x = cx + p.x / p.z * cx * .5, y = cy + p.y / p.z * cy * .5, r = Math.max(.4, (1 - p.z) * 2.2);
        ctx.fillStyle = `rgba(255,255,255,${Math.min(1, (1 - p.z) * 1.4).toFixed(2)})`;
        ctx.fillRect(x, y, r, r);
      });
      saverRAF = requestAnimationFrame(draw);
    };
    draw();
  }
  function stopSaver() { saverRun = false; cancelAnimationFrame(saverRAF); $('#saver').classList.remove('on'); }
  function resetIdle() { if (saverRun) { if (Date.now() - saverStart > 800) stopSaver(); return; } idleAt = Date.now(); }
  ['pointermove', 'pointerdown', 'keydown', 'wheel'].forEach(ev => addEventListener(ev, resetIdle, { passive: true }));
  setInterval(() => {
    if (state === 'desk' && saverOn && !saverRun && !$('#scr').classList.contains('on') && Date.now() - idleAt > saverSec * 1000) startSaver();
  }, 2000);

  /* ═══════════ окно «Метла» */
  function mkMetla(w, sec) {
    w.pre.innerHTML = `<div class="addr"><button class="nav bk" type="button" disabled>◀</button><button class="nav fw" type="button" disabled>▶</button>
      <div class="crumbs"><img src="img/icon.png" alt=""><i>▸</i><a data-c="computer">${T('Компьютер', 'Computer')}</a><i>▸</i><a data-c="cp">${T('Программы', 'Programs')}</a><i>▸</i><a data-c="top"><b style="font-weight:600">${T('Метла', 'Metla')}</b></a></div>
      <input class="srch" type="search" data-en-ph="Search: Metla" placeholder="Поиск: Метла"></div>`;
    const src = $('#metla-src'); while (src.firstChild) w.body.appendChild(src.firstChild);
    const content = $('.content', w.body), bk = $('.bk', w.pre), fw = $('.fw', w.pre), srch = $('.srch', w.pre);
    let hist = ['top'], pos = 0, lastQ = '', hi = -1;
    function go(id, push) {
      const t = id === 'top' ? null : $('#' + id, content);
      content.scrollTo({ top: t ? t.offsetTop - 10 : 0, behavior: 'smooth' });
      if (t) { t.classList.remove('flash'); void t.offsetWidth; t.classList.add('flash'); }
      if (push !== false) { hist = hist.slice(0, pos + 1); hist.push(id); pos = hist.length - 1; }
      bk.disabled = pos <= 0; fw.disabled = pos >= hist.length - 1;
    }
    bk.onclick = () => { if (pos > 0) { pos--; go(hist[pos], false); } };
    fw.onclick = () => { if (pos < hist.length - 1) { pos++; go(hist[pos], false); } };
    $('.crumbs', w.pre).onclick = e => {
      const a = e.target.closest('[data-c]'); if (!a) return;
      if (a.dataset.c === 'top') go('top'); else openApp(a.dataset.c);
    };
    function unmark() { $$('mark.hit', w.body).forEach(m => m.replaceWith(document.createTextNode(m.textContent))); content.normalize(); }
    function find(q) {
      unmark(); if (!q) return;
      if (q !== lastQ) { lastQ = q; hi = -1; }
      const low = q.toLowerCase(), list = [], tw = document.createTreeWalker(content, NodeFilter.SHOW_TEXT); let n;
      while ((n = tw.nextNode())) { const v = n.nodeValue.toLowerCase(); let i = v.indexOf(low); while (i >= 0) { list.push([n, i]); i = v.indexOf(low, i + low.length); } }
      if (!list.length) { S.err(); srch.classList.add('shake'); setTimeout(() => srch.classList.remove('shake'), 400); return; }
      hi = (hi + 1) % list.length; const [node, idx] = list[hi];
      const r = document.createRange(); r.setStart(node, idx); r.setEnd(node, idx + q.length);
      const m = document.createElement('mark'); m.className = 'hit'; r.surroundContents(m);
      const det = m.closest('details'); if (det) det.open = true;
      m.scrollIntoView({ block: 'center', behavior: 'smooth' });
    }
    srch.addEventListener('keydown', e => { if (e.key === 'Enter') find(srch.value.trim()); });
    srch.addEventListener('search', () => { if (!srch.value) unmark(); });
    w.body.addEventListener('click', e => {
      const t = e.target.closest('[data-go],[data-src],[data-act]'); if (!t) return;
      if (t.dataset.go) { e.preventDefault(); go(t.dataset.go); }
      else if (t.dataset.src) { $$('.shots figure', w.body).forEach(f => f.classList.toggle('sel', f === t)); openApp('viewer', t.dataset.src); }
      else if (t.dataset.act === 'cancel-setup') msg(L('Отменить установку Метлы?\nМетла будет скучать', 'Cancel Metla setup?\nMetla will miss you'), { icon: 'q', title: L('Мастер установки', 'Setup Wizard'),
        buttons: [[L('Да', 'Yes')], [L('Нет', 'No'), null, true]] });
    });
    w.reopen = s => go(s);
    w.onclose = () => { unmark(); while (w.body.firstChild) src.appendChild(w.body.firstChild); };
    if (sec) setTimeout(() => go(sec), 300);
  }

  /* ── проводник */
  function mkExplorer(w, arg) {
    const root = { name: 'computer', node: FS };
    let stack = [root], back = [], fwd = [], sel = null, q = '';
    const setArg = a => {
      if (a === 'bin') stack = [{ name: 'bin', bin: true }];
      else if (a && a.path) { stack = [root]; let n = FS; for (const p of a.path) { n = n.kids[p]; if (!n) break; stack.push({ name: p, node: n }); } }
      else if (a && a.node) stack = [{ name: a.name, node: a.node }];
      else stack = [root];
    };
    setArg(arg);
    w.pre.innerHTML = '<div class="addr"><button class="nav bk" type="button">◀</button><button class="nav fw" type="button">▶</button><div class="crumbs"></div><input class="srch" type="search"></div>';
    w.body.innerHTML = '<div class="cmdbar"></div><div class="ex"><div class="nav-pane"></div><div class="files" tabindex="0"></div></div><div class="status"></div>';
    const C = $('.crumbs', w.pre), CB = $('.cmdbar', w.body), NP = $('.nav-pane', w.body), F = $('.files', w.body), ST = $('.status', w.body), SR = $('.srch', w.pre);
    const cur = () => stack[stack.length - 1];
    const go = ns => { back.push(stack); fwd = []; stack = ns; sel = null; q = ''; SR.value = ''; render(); };
    $('.bk', w.pre).onclick = () => { if (back.length) { fwd.push(stack); stack = back.pop(); sel = null; render(); } };
    $('.fw', w.pre).onclick = () => { if (fwd.length) { back.push(stack); stack = fwd.pop(); sel = null; render(); } };
    SR.oninput = () => { q = SR.value.trim().toLowerCase(); render(); };
    const nameOf = s => s.bin ? L('Корзина', 'Recycle Bin') : s.node === FS ? L('Компьютер', 'Computer') : dn(s.name, s.node);
    function items() {
      const c = cur();
      if (c.bin) return BIN.map((b, i) => ({ key: i, label: EN && b.en ? b.en : b.n, icon: b.icon, b }));
      const kids = c.node.kids || {};
      return Object.keys(kids).sort((a, b) => (!!kids[b].kids - !!kids[a].kids) || a.localeCompare(b)).map(k => ({ key: k, label: dn(k, kids[k]), icon: nodeIcon(k, kids[k]), n: kids[k] }));
    }
    function renderCmd() {
      const c = cur(), isRoot = c.node === FS, isBin = !!c.bin;
      const B = (id, ru, en, dis) => `<button type="button" data-b="${id}"${dis ? ' disabled' : ''}>${esc(L(ru, en))}</button>`;
      CB.innerHTML = isBin ? B('empty', 'Очистить корзину', 'Empty the Recycle Bin', !BIN.length) + B('restore', 'Восстановить объект', 'Restore this item', sel == null)
        : isRoot ? B('sys', 'Свойства системы', 'System properties') + B('cp', 'Открыть панель управления', 'Open Control Panel') + B('metla', 'Освободить место (Метла)', 'Free up space (Metla)')
        : B('open', 'Открыть', 'Open', sel == null) + B('newf', 'Новая папка', 'New folder') + B('del', 'Удалить', 'Delete', sel == null) + B('prop', 'Свойства', 'Properties', sel == null);
    }
    function render() {
      const c = cur(), isRoot = c.node === FS, isBin = !!c.bin;
      if (isBin) w.setTitle('Корзина', 'Recycle Bin'); else if (isRoot) w.setTitle('Компьютер', 'Computer'); else w.setTitle(c.name, dn(c.name, c.node));
      w.setIcon(isBin ? (BIN.length ? 'i-binf' : 'i-bin') : isRoot ? 'i-comp' : 'i-folder');
      C.innerHTML = ico(isBin ? 'i-bin' : 'i-comp') + stack.map((s, i) => `<i>▸</i><a data-i="${i}">${esc(nameOf(s))}</a>`).join('');
      SR.placeholder = L('Поиск: ', 'Search ') + nameOf(c);
      renderCmd();
      const nv = (k, i, ru, en) => `<div data-n="${k}">${ico(i)}${esc(L(ru, en))}</div>`;
      NP.innerHTML = `<div class="h">${esc(L('Избранное', 'Favorites'))}</div>${nv('down', 'i-dl', 'Загрузки', 'Downloads')}${nv('desk', 'i-comp', 'Рабочий стол', 'Desktop')}
        <div class="h">${esc(L('Библиотеки', 'Libraries'))}</div>${nv('docs', 'i-folder', 'Документы', 'Documents')}${nv('pics', 'i-img', 'Изображения', 'Pictures')}
        <div class="h">${esc(L('Компьютер', 'Computer'))}</div>${nv('C:', 'i-sysdrive', 'Локальный диск (C:)', 'Local Disk (C:)')}${nv('D:', 'i-drive', 'Игры (D:)', 'Games (D:)')}${nv('bin', 'i-bin', 'Корзина', 'Recycle Bin')}`;
      let list = items(); if (q) list = list.filter(it => it.label.toLowerCase().includes(q));
      F.innerHTML = list.map(it => {
        const s = String(it.key) === String(sel) ? ' sel' : '';
        if (isRoot) {
          const n = it.n, lab = `${esc(L(n.label[0], n.label[1]))} (${it.key})`;
          if (!n.drive) return `<div class="fi drive${s}" data-k="${esc(it.key)}">${ico(it.icon)}<div>${lab}</div></div>`;
          const used = (n.total - n.free) / n.total * 100;
          return `<div class="fi drive${s}" data-k="${esc(it.key)}">${ico(it.icon)}<div>${lab}<div class="bar${used > 90 ? ' red' : ''}"><i style="width:${used}%"></i></div><span class="s">${esc(L(`${fmtG(n.free)} свободно из ${fmtG(n.total)}`, `${fmtG(n.free)} free of ${fmtG(n.total)}`))}</span></div></div>`;
        }
        return `<div class="fi${s}" data-k="${esc(it.key)}">${ico(it.icon)}${esc(it.label)}</div>`;
      }).join('') || `<div class="empty-note">${esc(isBin ? L('Корзина пуста. Метла бы гордилась.', 'The Recycle Bin is empty. Metla would be proud.') : q ? L('Ничего не найдено.', 'No items match your search.') : L('Эта папка пуста.', 'This folder is empty.'))}</div>`;
      ST.innerHTML = `<span>${esc(L('Элементов: ', 'Items: ') + list.length)}</span>` + (isRoot ? `<span>${esc(L('Диск C: почти заполнен — помогите ему Метлой', 'Drive C: is almost full — help it with Metla'))}</span>` : '');
    }
    w.refresh = render;
    w.reopen = a => { setArg(a); back = []; fwd = []; sel = null; render(); };
    function openItem(k) {
      const c = cur();
      if (c.bin) {
        const b = BIN[+k]; if (!b) return;
        if (b.txt) openApp('notepad', { name: L(b.n, b.en || b.n), text: L(b.txt[0], b.txt[1]) });
        else msg(L('Чтобы открыть этот файл, сначала восстановите его.', 'To open this file, restore it first.'), { title: L('Корзина', 'Recycle Bin') });
        return;
      }
      const n = (c.node.kids || {})[k]; if (!n) return;
      if (n.dvd) return msg(L('Вставьте диск в дисковод (E:).\nПодойдёт любой, кроме блина.', 'Please insert a disc into drive (E:).\nAny disc will do, except a pancake.'), { icon: 'warn', title: 'E:\\' });
      if (n.kids) return go(stack.concat([{ name: k, node: n }]));
      openFile(k, n);
    }
    function delItem(k) {
      const c = cur();
      if (c.bin) {
        const b = BIN[+k]; if (!b) return;
        return msg(L(`Удалить «${b.n}» безвозвратно?`, `Permanently delete '${b.en || b.n}'?`), { icon: 'warn', title: L('Удаление файла', 'Delete File'),
          buttons: [[L('Да', 'Yes'), () => { BIN.splice(+k, 1); S.crumple(); sel = null; refreshAll(); }, true], [L('Нет', 'No')]] });
      }
      const n = (c.node.kids || {})[k]; if (!n) return;
      if (n.drive || n.dvd) return msg(L('Диск удалить нельзя. Можно только отформатировать. Шутка — это тоже нельзя.', 'You cannot delete a drive. Only format it. Just kidding — you cannot do that either.'), { icon: 'warn' });
      if (n.sys || k === 'Windows' || stack.some(s => s.name === 'Windows')) {
        return msg(L(`Удалить «${k}»?\n\nКомпьютер может обидеться.`, `Delete '${k}'?\n\nYour computer may get offended.`), { icon: 'warn', title: L('Удаление', 'Delete'),
          buttons: [[L('Удалить', 'Delete'), bsod], [L('Отмена', 'Cancel'), null, true]] });
      }
      if (n.dl || n.app === 'metla' || k === 'Метла') return msg(L('Метлу удалить нельзя — вдруг пригодится', 'You cannot delete Metla — it might come in handy'));
      msg(L(`Переместить «${dn(k, n)}» в корзину?`, `Move '${dn(k, n)}' to the Recycle Bin?`), { icon: 'q', title: L('Удаление файла', 'Delete File'),
        buttons: [[L('Да', 'Yes'), () => { const kids = c.node.kids; delete kids[k]; BIN.push({ n: k, en: n.en, icon: nodeIcon(k, n), node: n, from: kids }); S.crumple(); sel = null; refreshAll(); }, true], [L('Нет', 'No')]] });
    }
    function props(k) {
      const c = cur(), n = c.node.kids[k];
      msg(L(`${dn(k, n)}\n\nТип: ${n.kids ? 'Папка с файлами' : 'Файл'}\nРасположение: ${stack.map(nameOf).join('\\')}\nРазмер: ${n.kids ? Object.keys(n.kids).length + ' объектов' : '1 337 байт'}\nМусор: не обнаружен`,
        `${dn(k, n)}\n\nType: ${n.kids ? 'File folder' : 'File'}\nLocation: ${stack.map(nameOf).join('\\')}\nSize: ${n.kids ? Object.keys(n.kids).length + ' items' : '1,337 bytes'}\nJunk: none found`), { title: L('Свойства', 'Properties') });
    }
    F.addEventListener('click', e => {
      const fi = e.target.closest('.fi'); sel = fi ? fi.dataset.k : null;
      $$('.fi', F).forEach(x => x.classList.toggle('sel', x === fi)); renderCmd();
    });
    F.addEventListener('dblclick', e => { const fi = e.target.closest('.fi'); if (fi) openItem(fi.dataset.k); });
    F.addEventListener('pointerup', e => { if (e.pointerType !== 'mouse') { const fi = e.target.closest('.fi'); if (fi) openItem(fi.dataset.k); } });
    F.addEventListener('contextmenu', e => {
      const fi = e.target.closest('.fi'); e.preventDefault(); e.stopPropagation();
      if (!fi) return; sel = fi.dataset.k; $$('.fi', F).forEach(x => x.classList.toggle('sel', x === fi)); renderCmd();
      const k = sel, isBin = !!cur().bin, isRoot = cur().node === FS;
      menu(isBin ? [{ t: L('Восстановить', 'Restore'), b: true, f: () => restoreBin(+k) }, '-', { t: L('Удалить', 'Delete'), f: () => delItem(k) }]
        : [{ t: L('Открыть', 'Open'), b: true, f: () => openItem(k) }, ...(isRoot ? [] : ['-', { t: L('Удалить', 'Delete'), f: () => delItem(k) }, '-', { t: L('Свойства', 'Properties'), f: () => props(k) }])], e.clientX, e.clientY);
    });
    F.addEventListener('keydown', e => {
      if (sel == null) return;
      if (e.key === 'Delete') delItem(sel); if (e.key === 'Enter') openItem(sel);
    });
    CB.addEventListener('click', e => {
      const b = e.target.closest('[data-b]'); if (!b) return; const a = b.dataset.b;
      if (a === 'empty') emptyBin(); else if (a === 'restore') restoreBin(+sel);
      else if (a === 'sys' || a === 'cp' || a === 'metla') openApp(a);
      else if (a === 'open') openItem(sel); else if (a === 'del') delItem(sel); else if (a === 'prop') props(sel);
      else if (a === 'newf') {
        const kids = cur().node.kids = cur().node.kids || {};
        let name = L('Новая папка', 'New folder'), i = 2; while (kids[name]) name = L('Новая папка', 'New folder') + ` (${i++})`;
        kids[name] = { kids: {} }; S.click(); render();
      }
    });
    NP.addEventListener('click', e => {
      const d = e.target.closest('[data-n]'); if (!d) return; const k = d.dataset.n;
      const user = ['C:', 'Пользователи', 'Гость'];
      const path = p => { const s = [root]; let n = FS; for (const x of p) { n = n.kids[x]; s.push({ name: x, node: n }); } return s; };
      if (k === 'desk') showDesktop();
      else if (k === 'bin') go([{ name: 'bin', bin: true }]);
      else if (k === 'down') go(path(user.concat('Загрузки')));
      else if (k === 'docs') go(path(user.concat('Документы')));
      else if (k === 'pics') go(path(user.concat('Изображения')));
      else go(path([k]));
    });
    C.addEventListener('click', e => { const a = e.target.closest('[data-i]'); if (a && +a.dataset.i < stack.length - 1) go(stack.slice(0, +a.dataset.i + 1)); });
    render();
  }
  function openFile(name, n) {
    if (n.app) return openApp(n.app);
    if (n.doc === 'readme') return openApp('notepad', { doc: 'readme' });
    if (n.txt) return openApp('notepad', { name: dn(name, n), text: L(n.txt[0], n.txt[1]) });
    if (n.img) return openApp('viewer', n.img);
    if (n.dl) return download();
    if (n.ram) return openApp('ie', 'http://download-more-ram.example');
    const ext = (name.split('.').pop() || '').toLowerCase();
    if (ext === 'tmp') return msg(L('Это временный файл. Метла удалила бы его ещё вчера.', 'This is a temporary file. Metla would have deleted it yesterday.'));
    if (ext === 'dll' || ext === 'exe') return msg(L('Доступ запрещён. Даже вам. Даже по пятницам.', 'Access denied. Even for you. Even on Fridays.'), { icon: 'err', title: name });
    if (ext === 'doc' || ext === 'docx') return msg(L('Word не установлен. Зато установлена Метла', 'Word is not installed. But Metla is'), { icon: 'warn', title: name });
    msg(L(`Windows не удаётся открыть этот файл:\n${name}\n\nВозможно, это просто мусор.`, `Windows cannot open this file:\n${name}\n\nIt may just be junk.`), { icon: 'warn' });
  }

  /* ── Центр загрузок: все платформы; недоступные файлы помечаются «скоро» */
  function mkDownloads(w) {
    const rows = [
      ['Windows 10 / 11', 'Metla-Setup.zip', 'i-exe', ['Установщик: распакуйте и запустите Metla-Setup.exe', 'Installer: extract and run Metla-Setup.exe']],
      ['Android 8+', 'Metla-Android.zip', 'i-dl', ['Скачайте на телефон, откройте архив в приложении «Файлы» и нажмите Metla-Android.apk. Разрешите установку из этого источника.', 'Download on your phone, open the archive in the Files app and tap Metla-Android.apk. Allow installs from this source.']],
      ['macOS 11+ (Apple Silicon)', 'Metla-macOS-arm64.zip', 'i-comp', ['Метла.app: правый щелчок → Открыть', 'Metla.app: right-click → Open']],
      ['macOS 11+ (Intel)', 'Metla-macOS-x64.zip', 'i-comp', ['Метла.app: правый щелчок → Открыть', 'Metla.app: right-click → Open']],
      ['Linux x64', 'Metla-Linux-x64.tar.gz', 'i-cmd', ['Распакуйте и запустите install.sh', 'Extract and run install.sh']],
    ];
    w.body.innerHTML = `<div class="pad"><h2>${T('Скачать Метлу', 'Download Metla')}</h2>
      <table class="list-tbl">${rows.map(r => `<tr data-f="${r[1]}"><td style="width:40px">${ico(r[2])}</td><td><b>${r[0]}</b><div class="meta">${T(r[3][0], r[3][1])}</div></td><td class="st" style="text-align:right;white-space:nowrap">…</td></tr>`).join('')}</table>
      <div class="info"><span class="ii">i</span><div>${T('Метла бесплатна. Если она вам помогла — можно поддержать автора.', 'Metla is free. If it helped you, you can support the author.')}
      <a href="https://dalink.to/dokkitheone" target="_blank" rel="noopener">${T('Поддержать автора', 'Support the author')}</a></div></div></div>`;
    $$('tr[data-f]', w.body).forEach(tr => {
      const f = tr.dataset.f, st = $('.st', tr);
      fetch(f, { method: 'HEAD' }).then(r => {
        if (!r.ok) throw 0;
        const mb = (+r.headers.get('content-length') || 0) / 1048576;
        st.innerHTML = `<a class="btn" href="${f}" download>${esc(L('Скачать', 'Download'))}</a><div class="meta">${mb ? (mb < 1 ? mb.toFixed(2) : mb.toFixed(1)).replace('.', EN ? '.' : ',') + ' ' + L('МБ', 'MB') : ''}</div>`;
      }).catch(() => { st.innerHTML = `<span class="meta">${esc(L('скоро', 'coming soon'))}</span>`; });
    });
    w.el.style.height = 'auto';
  }

  /* ── Дефрагментация диска: ностальгическая анимация блоков */
  function mkDefrag(w) {
    w.body.innerHTML = `<div class="pad"><h2>${T('Дефрагментация диска', 'Disk Defragmenter')}</h2>
      <div class="row"><b>C:\\</b><span class="meta st">${T('Последний запуск: никогда', 'Last run: never')}</span></div>
      <canvas width="560" height="220" style="display:block;width:100%;border:1px solid #8ea4c0;background:#fff"></canvas>
      <div class="row" style="justify-content:flex-end"><button class="btn an" type="button">${T('Анализировать', 'Analyze')}</button><button class="btn def go" type="button">${T('Дефрагментировать', 'Defragment')}</button></div></div>`;
    const cv = $('canvas', w.body), ctx = cv.getContext('2d'), st = $('.st', w.body), C = 56, R = 22, N = C * R;
    let cells = Array.from({ length: N }, () => { const r = Math.random(); return r < .28 ? 0 : r < .62 ? 1 : 2; }), timer = 0;
    const COL = ['#fff', '#2a6fd0', '#e2402a']; // свободно, на месте, фрагментировано
    const draw = () => cells.forEach((c, i) => { ctx.fillStyle = COL[c]; ctx.fillRect((i % C) * 10 + 1, Math.floor(i / C) * 10 + 1, 8, 8); });
    draw();
    const frag = () => Math.round(cells.filter(c => c === 2).length / N * 100);
    $('.an', w.body).onclick = () => { st.textContent = L(`Фрагментировано: ${frag()}%`, `${frag()}% fragmented`); };
    $('.go', w.body).onclick = () => {
      clearInterval(timer);
      timer = setInterval(() => {
        const i = cells.indexOf(2);
        if (i < 0) {
          clearInterval(timer); cells.sort((a, b) => (b === 1) - (a === 1)); draw();
          st.textContent = L('Готово. Кстати, SSD дефрагментировать не нужно — а мусор уберёт Метла.', 'Done. By the way, SSDs need no defragmentation — and Metla removes the junk.');
          return;
        }
        cells[i] = 1; const f = cells.indexOf(0); if (f >= 0 && Math.random() < .5) { cells[f] = 1; cells[i] = 0; }
        st.textContent = L(`Дефрагментация… осталось ${frag()}%`, `Defragmenting… ${frag()}% left`); draw();
      }, 12);
    };
    w.onclose = () => clearInterval(timer);
  }

  /* ── Проигрыватель трейлера */
  function mkVideo(w) {
    w.body.style.background = '#000';
    w.body.innerHTML = '<video src="trailer/trailer.mp4" poster="trailer/poster.jpg" controls autoplay playsinline style="flex:1;width:100%;min-height:0;background:#000"></video>';
    w.onclose = () => { const v = $('video', w.body); if (v) v.pause(); };
  }

  /* ── Блокнот */
  function mkNotepad(w, arg) {
    arg = arg || {};
    let name = arg.icon ? iconPlain(arg.icon) : arg.name || (arg.doc === 'readme' ? L('Прочти меня.txt', 'Read me.txt') : L('Безымянный', 'Untitled'));
    const text = arg.icon ? (arg.icon.doc || '') : arg.text != null ? arg.text : arg.doc === 'readme' ? L(README[0], README[1]) : '';
    w.body.innerHTML = `<div class="menubar"><span data-m="file">${T('Файл', 'File')}</span><span data-m="edit">${T('Правка', 'Edit')}</span><span data-m="fmt">${T('Формат', 'Format')}</span><span data-m="help">${T('Справка', 'Help')}</span></div><textarea class="np" spellcheck="false"></textarea>`;
    const ta = $('textarea', w.body); ta.value = text; let dirty = false;
    const setT = () => w.setTitle(`${dirty ? '*' : ''}${name} — Блокнот`, `${dirty ? '*' : ''}${name} — Notepad`);
    setT();
    ta.addEventListener('input', () => { if (arg.icon) arg.icon.doc = ta.value; if (!dirty) { dirty = true; setT(); } });
    const save = () => {
      const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([ta.value], { type: 'text/plain;charset=utf-8' }));
      a.download = /\.txt$/i.test(name) ? name : name + '.txt'; document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 3000); dirty = false; setT();
    };
    const openF = () => {
      const i = document.createElement('input'); i.type = 'file'; i.accept = '.txt,text/plain';
      i.onchange = () => { const f = i.files[0]; if (f) f.text().then(t => { ta.value = t; name = f.name; dirty = false; setT(); }); };
      i.click();
    };
    ta.addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); save(); } });
    menubar(w, {
      file: () => [{ t: L('Создать', 'New'), f: () => { ta.value = ''; name = L('Безымянный', 'Untitled'); dirty = false; setT(); } },
        { t: L('Новое окно', 'New window'), f: () => openApp('notepad') }, { t: L('Открыть…', 'Open…'), f: openF },
        { t: L('Сохранить', 'Save'), k: 'Ctrl+S', f: save }, '-', { t: L('Выход', 'Exit'), f: () => close(w) }],
      edit: () => [{ t: L('Отменить', 'Undo'), k: 'Ctrl+Z', f: () => { ta.focus(); document.execCommand('undo'); } }, '-',
        { t: L('Выделить всё', 'Select All'), k: 'Ctrl+A', f: () => { ta.focus(); ta.select(); } },
        { t: L('Время и дата', 'Time/Date'), k: 'F5', f: () => { ta.setRangeText(new Date().toLocaleString(EN ? 'en-US' : 'ru-RU'), ta.selectionStart, ta.selectionEnd, 'end'); ta.dispatchEvent(new Event('input')); ta.focus(); } }],
      fmt: () => [{ t: L('Перенос по словам', 'Word Wrap'), chk: !ta.classList.contains('nowrap'), f: () => ta.classList.toggle('nowrap') },
        { t: L('Шрифт…', 'Font…'), f: () => msg(L('Доступен один шрифт — Consolas. Мы проверили, он лучший.', 'One font is available — Consolas. We checked, it is the best.'), { title: L('Шрифт', 'Font') }) }],
      help: () => [{ t: L('О программе', 'About Notepad'), f: () => openApp('sys') }],
    });
    w.beforeClose = () => {
      if (!dirty || arg.icon) return true;
      msg(L(`Сохранить изменения в «${name}»?`, `Do you want to save changes to '${name}'?`), { icon: 'q', title: L('Блокнот', 'Notepad'),
        buttons: [[L('Сохранить', 'Save'), () => { save(); close(w, true); }, true], [L('Не сохранять', 'Don’t Save'), () => close(w, true)], [L('Отмена', 'Cancel')]] });
      return false;
    };
    setTimeout(() => ta.focus(), 50);
  }

  /* ── Калькулятор */
  function mkCalc(w) {
    w.body.innerHTML = '<div class="calc"><div class="disp"><div class="h"></div><div class="v">0</div></div><div class="keys2"></div></div>';
    const V = $('.v', w.body), H = $('.h', w.body), box = $('.keys2', w.body);
    let cur = '0', acc = null, op = null, fresh = true, hist = '';
    const sym = o => ({ '+': '+', '-': '−', '*': '×', '/': '÷' })[o];
    ['←', 'CE', 'C', '±', '√', '7', '8', '9', '/', '%', '4', '5', '6', '*', '1/x', '1', '2', '3', '-', '=', '0', '.', '+'].forEach(k => {
      const b = el('button', k === '=' ? 'eq' : '', esc(sym(k) || k)); b.type = 'button';
      if (k === '0') b.style.gridColumn = 'span 2';
      b.onclick = () => press(k); box.appendChild(b);
    });
    const num = () => parseFloat(cur) || 0;
    const fmt = n => !isFinite(n) ? 'ERR' : (Math.abs(n) >= 1e15 || (Math.abs(n) < 1e-9 && n !== 0)) ? n.toExponential(8) : String(parseFloat(n.toPrecision(14)));
    const calc = (a, b, o) => o === '+' ? a + b : o === '-' ? a - b : o === '*' ? a * b : a / b;
    const show = () => { V.textContent = cur; V.classList.toggle('sm', cur.length > 16 || /[^\d.\-e+]/.test(cur)); H.textContent = hist; };
    const divZero = () => { cur = L('На ноль делить нельзя. Даже Метле.', 'Cannot divide by zero. Not even Metla.'); hist = ''; acc = null; op = null; fresh = true; S.err(); show(); };
    function press(k) {
      if (/\d/.test(k)) { cur = fresh || cur === '0' ? k : (cur.length < 16 ? cur + k : cur); fresh = false; }
      else if (k === '.') { if (fresh) { cur = '0.'; fresh = false; } else if (!cur.includes('.')) cur += '.'; }
      else if ('+-*/'.includes(k)) {
        if (op && !fresh) { if (op === '/' && num() === 0) return divZero(); acc = calc(acc, num(), op); } else acc = num();
        op = k; fresh = true; hist = `${fmt(acc)} ${sym(k)}`; cur = fmt(acc);
      } else if (k === '=') {
        if (!op) return show();
        const b = num(); if (op === '/' && b === 0) return divZero();
        const r = calc(acc, b, op); hist = `${fmt(acc)} ${sym(op)} ${fmt(b)} =`; cur = fmt(r); op = null; acc = null; fresh = true;
        if (cur === '5318008') hist += '';
        if (cur === '42') hist += L(' — ответ на главный вопрос', ' — the answer to everything');
        if (cur === '1337') hist += ' — h4x0r';
      } else if (k === 'C') { cur = '0'; acc = null; op = null; hist = ''; fresh = true; }
      else if (k === 'CE') { cur = '0'; fresh = true; }
      else if (k === '←') { if (!fresh) { cur = cur.length > 1 ? cur.slice(0, -1) : '0'; if (cur === '-') cur = '0'; } }
      else if (k === '±') { if (num() !== 0) cur = cur.startsWith('-') ? cur.slice(1) : '-' + cur; }
      else if (k === '√') { const n = num(); if (n < 0) { cur = L('Мнимые числа не завезли', 'No imaginary numbers here'); S.err(); } else { hist = `√(${fmt(n)})`; cur = fmt(Math.sqrt(n)); } fresh = true; }
      else if (k === '%') { cur = fmt(acc != null ? acc * num() / 100 : num() / 100); fresh = true; }
      else if (k === '1/x') { const n = num(); if (n === 0) return divZero(); hist = `1/(${fmt(n)})`; cur = fmt(1 / n); fresh = true; }
      show();
    }
    w.onkey = e => {
      const map = { Enter: '=', '=': '=', Escape: 'C', Backspace: '←', Delete: 'CE', ',': '.' };
      const k = map[e.key] || e.key;
      if (/^[\d.+\-*/%=]$/.test(k) || ['C', '←', 'CE'].includes(k)) { press(k); return true; }
    };
    w.el.style.height = 'auto';
  }

  /* ── Мины */
  function mkMines(w) {
    const N = 9, M = 10; let cells, over, started, flags, opened, timer, t0, lp = 0, lpUsed = false;
    w.body.innerHTML = `<div class="menubar"><span data-m="game">${T('Игра', 'Game')}</span><span data-m="help">${T('Справка', 'Help')}</span></div>
      <div style="flex:1;display:flex;padding:8px;background:#c0c0c0"><div class="mines"><div class="top"><div class="lcd mc">010</div><button class="mface" type="button">🙂</button><div class="lcd tm">000</div></div><div class="grid" style="grid-template-columns:repeat(${N},24px)"></div></div></div>`;
    const G = $('.grid', w.body), face = $('.mface', w.body), mc = $('.mc', w.body), tm = $('.tm', w.body);
    const pad = n => String(Math.max(-99, Math.min(999, n))).padStart(3, '0');
    const nb = i => { const x = i % N, y = (i / N) | 0, r = []; for (let dy = -1; dy <= 1; dy++) for (let dx = -1; dx <= 1; dx++) { const X = x + dx, Y = y + dy; if ((dx || dy) && X >= 0 && X < N && Y >= 0 && Y < N) r.push(Y * N + X); } return r; };
    function reset() {
      clearInterval(timer); over = false; started = false; flags = 0; opened = 0; tm.textContent = '000'; face.textContent = '🙂'; mc.textContent = pad(M);
      G.innerHTML = ''; cells = [];
      for (let i = 0; i < N * N; i++) { const c = el('div', 'c'); c.dataset.i = i; G.appendChild(c); cells.push({ el: c, mine: false, open: false, flag: false, n: 0 }); }
    }
    function plant(safe) {
      const avoid = new Set([safe, ...nb(safe)]); let k = 0;
      while (k < M) { const i = Math.floor(Math.random() * N * N); if (avoid.has(i) || cells[i].mine) continue; cells[i].mine = true; k++; }
      cells.forEach((c, i) => { c.n = nb(i).filter(j => cells[j].mine).length; });
    }
    function open(i) {
      const c = cells[i]; if (c.open || c.flag || over) return;
      if (!started) { started = true; plant(i); t0 = Date.now(); timer = setInterval(() => { tm.textContent = pad(Math.floor((Date.now() - t0) / 1000)); }, 1000); }
      if (c.mine) { c.el.classList.add('o', 'boom'); c.el.textContent = '💣'; return lose(); }
      const st = [i];
      while (st.length) {
        const j = st.pop(), d = cells[j]; if (d.open || d.flag) continue;
        d.open = true; opened++; d.el.classList.add('o');
        if (d.n) { d.el.textContent = d.n; d.el.classList.add('n' + d.n); } else nb(j).forEach(k => { if (!cells[k].open) st.push(k); });
      }
      if (opened === N * N - M) win();
    }
    function lose() {
      over = true; clearInterval(timer); face.textContent = '😵'; S.err();
      cells.forEach(c => { if (c.mine && !c.open) { c.el.classList.add('o'); c.el.textContent = '💣'; } else if (c.flag && !c.mine) c.el.textContent = '❌'; });
      setTimeout(() => venikSay(L('Бывает! Метла подметёт осколки', 'It happens! Metla will sweep up the pieces')), 600);
    }
    function win() {
      over = true; clearInterval(timer); face.textContent = '😎'; S.chime(); mc.textContent = '000';
      cells.forEach(c => { if (c.mine) c.el.textContent = '🚩'; });
      const sec = Math.floor((Date.now() - t0) / 1000);
      setTimeout(() => msg(L(`Победа! Время: ${sec} с.\nВы прирождённый сапёр.`, `You win! Time: ${sec} s.\nA natural.`), { title: L('Мины', 'Mines') }), 300);
    }
    function flag(c) {
      const d = cells[+c.dataset.i]; if (d.open || over) return;
      d.flag = !d.flag; c.textContent = d.flag ? '🚩' : ''; flags += d.flag ? 1 : -1; mc.textContent = pad(M - flags);
    }
    G.addEventListener('click', e => { const c = e.target.closest('.c'); if (lpUsed) { lpUsed = false; return; } if (c) open(+c.dataset.i); });
    G.addEventListener('contextmenu', e => { e.preventDefault(); e.stopPropagation(); const c = e.target.closest('.c'); if (c) flag(c); });
    G.addEventListener('pointerdown', e => {
      if (!over && e.button === 0) face.textContent = '😮';
      const c = e.target.closest('.c');
      if (c && e.pointerType === 'touch') lp = setTimeout(() => { lpUsed = true; flag(c); }, 450);
    });
    G.addEventListener('pointerup', () => { clearTimeout(lp); if (!over) face.textContent = '🙂'; });
    G.addEventListener('dblclick', e => {
      const c = e.target.closest('.c'); if (!c) return; const i = +c.dataset.i, d = cells[i];
      if (d.open && d.n && nb(i).filter(j => cells[j].flag).length === d.n) nb(i).forEach(open);
    });
    face.onclick = reset;
    menubar(w, {
      game: () => [{ t: L('Новая игра', 'New Game'), k: 'F2', f: reset }, '-', { t: L('Выход', 'Exit'), f: () => close(w) }],
      help: () => [{ t: L('Как играть', 'How to play'), f: () => msg(L('Левая кнопка — открыть клетку.\nПравая кнопка (или долгое нажатие) — флажок.\nЧисло — сколько мин вокруг.\nДвойной щелчок по числу открывает соседей.', 'Left click opens a cell.\nRight click (or long press) places a flag.\nA number shows how many mines are around.\nDouble-click a number to open its neighbors.'), { title: L('Мины', 'Mines') }) }],
    });
    w.onkey = e => { if (e.key === 'F2') { reset(); return true; } };
    w.onclose = () => clearInterval(timer);
    w.el.style.width = '312px'; w.el.style.height = 'auto';
    reset();
  }

  /* ── Рисовалка */
  function mkPaint(w) {
    const colors = ['#000000', '#7f7f7f', '#880015', '#ed1c24', '#ff7f27', '#fff200', '#22b14c', '#00a2e8', '#3f48cc', '#a349a4', '#ffffff', '#c3c3c3', '#b97a57', '#ffaec9', '#ffc90e', '#b5e61d', '#99d9ea', '#7092be'];
    w.body.innerHTML = `<div class="paint"><div class="ptools">
      <button class="btn t on" type="button" data-t="brush">${T('Кисть', 'Brush')}</button><button class="btn t" type="button" data-t="spray">${T('Распылитель', 'Airbrush')}</button><button class="btn t" type="button" data-t="eraser">${T('Ластик', 'Eraser')}</button>
      <select class="inp sz"><option value="2">2px</option><option value="5" selected>5px</option><option value="10">10px</option><option value="24">24px</option></select>
      <span style="display:flex;gap:3px;flex-wrap:wrap;max-width:250px">${colors.map((c, i) => `<button type="button" class="sw${i ? '' : ' on'}" data-c="${c}" style="background:${c}"></button>`).join('')}</span>
      <input type="color" class="cc" value="#000000">
      <button class="btn" type="button" data-a="broom">${T('Нарисовать метлу', 'Draw a broom')}</button><button class="btn" type="button" data-a="clear">${T('Очистить', 'Clear')}</button><button class="btn" type="button" data-a="save">${T('Сохранить', 'Save')}</button>
      </div><div class="pcanvas"><canvas width="900" height="560"></canvas></div><div class="status"><span class="pos">0, 0 px</span><span>900 × 560 px</span></div></div>`;
    const cv = $('canvas', w.body), ctx = cv.getContext('2d'), tools = $('.ptools', w.body);
    let tool = 'brush', color = '#000000', size = 5, drawing = false, last = null, sprayT = 0, pt = null;
    const clear = () => { ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, cv.width, cv.height); };
    clear();
    const xy = e => { const r = cv.getBoundingClientRect(); return [(e.clientX - r.left) * cv.width / r.width, (e.clientY - r.top) * cv.height / r.height]; };
    const spray = () => { if (!pt) return; ctx.fillStyle = color; for (let i = 0; i < 18; i++) { const a = Math.random() * 6.28, r = Math.random() * size * 3; ctx.fillRect(pt[0] + Math.cos(a) * r, pt[1] + Math.sin(a) * r, 1.5, 1.5); } };
    const line = (a, b) => { ctx.strokeStyle = tool === 'eraser' ? '#fff' : color; ctx.lineWidth = tool === 'eraser' ? size * 3 : size; ctx.lineCap = ctx.lineJoin = 'round'; ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]); ctx.stroke(); };
    cv.addEventListener('pointerdown', e => {
      cv.setPointerCapture(e.pointerId); drawing = true; last = pt = xy(e);
      if (tool === 'spray') { spray(); sprayT = setInterval(spray, 30); } else line(last, last);
    });
    cv.addEventListener('pointermove', e => {
      const p = xy(e); $('.pos', w.body).textContent = `${Math.round(p[0])}, ${Math.round(p[1])} px`;
      if (!drawing) return; pt = p; if (tool !== 'spray') { line(last, p); last = p; }
    });
    const stop = () => { drawing = false; clearInterval(sprayT); };
    cv.addEventListener('pointerup', stop); cv.addEventListener('pointercancel', stop);
    tools.addEventListener('click', e => {
      const b = e.target.closest('button'); if (!b) return;
      if (b.dataset.t) { tool = b.dataset.t; $$('.t', tools).forEach(x => x.classList.toggle('on', x === b)); }
      if (b.dataset.c) { color = b.dataset.c; $$('.sw', tools).forEach(x => x.classList.toggle('on', x === b)); $('.cc', tools).value = color; }
      if (b.dataset.a === 'clear') clear();
      if (b.dataset.a === 'broom') {
        ctx.save(); ctx.textAlign = 'center'; ctx.textBaseline = 'middle'; const im = new Image(); im.onload = () => ctx.drawImage(im, cv.width / 2 - 90, cv.height / 2 - 170, 180, 180); im.src = 'img/icon.png';
        ctx.fillStyle = color; ctx.font = 'bold 48px "Segoe UI",sans-serif'; ctx.fillText(L('МЕТЛА', 'METLA'), cv.width / 2, cv.height / 2 + 120); ctx.restore();
      }
      if (b.dataset.a === 'save') cv.toBlob(bl => {
        const a = document.createElement('a'); a.href = URL.createObjectURL(bl); a.download = L('рисунок.png', 'drawing.png');
        document.body.appendChild(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 3000);
      });
    });
    $('.sz', tools).onchange = e => { size = +e.target.value; };
    $('.cc', tools).oninput = e => { color = e.target.value; $$('.sw', tools).forEach(x => x.classList.remove('on')); };
    w.onclose = () => clearInterval(sprayT);
  }

  /* ── Командная строка */
  const HACK = `#include <metla.h>\n\nint main(void) {\n    firewall_bypass(PENTAGON, "password123");\n    for (long i = 0; i < 1e9; i++) download_ram(i);\n    if (system32.exists()) printf("не трогаем / hands off");\n    sweep(&disk_c, JUNK_ONLY);\n    mainframe.hack(STYLE_HOLLYWOOD);\n    return ACCESS_GRANTED;\n}\n\n`;
  const METLA_ASCII = `        ||\n        ||\n        ||\n       /||\\\n      //||\\\\\n     ///||\\\\\\\n    ////||\\\\\\\\\n      МЕТЛА 3.0`;
  function mkCmd(w) {
    w.body.innerHTML = '<div class="cmd"></div>';
    const box = $('.cmd', w.body), out = el('div'), line = el('div', 'ln'), pr = el('span'), inp = el('input');
    inp.spellcheck = false; inp.autocomplete = 'off'; line.append(pr, inp); box.append(out, line);
    let fsPath = ['C:', 'Пользователи', 'Гость'], hist = [], hi = 0, mode = null, hackPre = null, hackI = 0, mxStop = null;
    const promptStr = () => fsPath.map((p, i) => i ? dn(p, nodeAt(fsPath.slice(0, i + 1))) : p).join('\\') + (fsPath.length === 1 ? '\\' : '') + '>';
    const setPr = () => { pr.textContent = mode === 'hack' ? '' : promptStr(); };
    const print = (s, color) => { const d = el('div'); d.textContent = s == null ? '' : s; if (color) d.style.color = color; out.appendChild(d); box.scrollTop = box.scrollHeight; };
    print(L('Метла Windows [Версия 7.0.2026]', 'Metla Windows [Version 7.0.2026]'));
    print(L('(c) Корпорация Метла, 2026. Все права подметены.', '(c) Metla Corporation, 2026. All rights swept.')); print('');
    setPr();
    box.addEventListener('click', () => { if (!String(getSelection())) inp.focus(); });
    setTimeout(() => inp.focus(), 50);
    inp.addEventListener('keydown', e => {
      if (mode === 'hack') {
        e.preventDefault();
        if (e.key === 'Escape') { mode = null; box.style.color = ''; print(''); print(L('Взлом завершён. Пентагон в шоке.', 'Hack complete. The Pentagon is shocked.'), '#0f0'); setPr(); return; }
        for (let i = 0; i < 4; i++) { hackPre.textContent += HACK[hackI % HACK.length]; hackI++; }
        box.scrollTop = box.scrollHeight; return;
      }
      if (e.key === 'Enter') {
        const v = inp.value; inp.value = ''; print(promptStr() + v);
        if (mode && mode.ask) { const f = mode.ask; mode = null; f(v.trim().toLowerCase()); }
        else { if (v.trim()) { hist.push(v); hi = hist.length; } run(v.trim()); }
        setPr(); box.scrollTop = box.scrollHeight;
      } else if (e.key === 'ArrowUp') { if (hi > 0) inp.value = hist[--hi]; e.preventDefault(); }
      else if (e.key === 'ArrowDown') { if (hi < hist.length - 1) inp.value = hist[++hi]; else { hi = hist.length; inp.value = ''; } e.preventDefault(); }
    });
    async function fakeFormat(drive) {
      const d = el('div'); out.appendChild(d);
      for (let p = 0; p <= 100; p += 4) { d.textContent = L(`Форматирование ${drive}... ${p}% завершено`, `Formatting ${drive}... ${p} percent completed`); box.scrollTop = box.scrollHeight; await sleep(90); }
      print(L('Форматирование завершено.', 'Format complete.')); await sleep(700);
      print(L('…Шутка! Все файлы на месте. Метла удаляет только мусор.', '…Just kidding! All files are safe. Metla only deletes junk.'), '#ffd75a');
      venikSay(L('Попались? Настоящая Метла никогда не форматирует диски.', 'Got you? The real Metla never formats drives.'));
    }
    function matrix() {
      const cv = document.createElement('canvas'); cv.style.cssText = 'position:absolute;inset:0;width:100%;height:100%;z-index:3;cursor:pointer';
      w.body.appendChild(cv); const ctx = cv.getContext('2d');
      const W2 = cv.width = w.body.clientWidth, H2 = cv.height = w.body.clientHeight, fs = 14;
      const drops = Array.from({ length: Math.ceil(W2 / fs) }, () => Math.random() * -50), chars = 'アイウエオカキクケコサシスセソ0123456789МЕТЛАmetla';
      let raf;
      const step = () => {
        ctx.fillStyle = 'rgba(0,0,0,.08)'; ctx.fillRect(0, 0, W2, H2); ctx.fillStyle = '#0f0'; ctx.font = fs + 'px monospace';
        drops.forEach((y, i) => { ctx.fillText(chars[Math.floor(Math.random() * chars.length)], i * fs, y * fs); drops[i] = (y * fs > H2 && Math.random() > .975) ? 0 : y + 1; });
        raf = requestAnimationFrame(step);
      };
      step();
      mxStop = () => { cancelAnimationFrame(raf); cv.remove(); mxStop = null; inp.focus(); print(L('Вы проснулись. Это была всего лишь командная строка.', 'You woke up. It was just a command prompt.'), '#0f0'); };
      cv.addEventListener('click', () => mxStop && mxStop());
      setTimeout(() => inp.addEventListener('keydown', () => mxStop && mxStop(), { once: true }), 50);
    }
    function tree(n, pre, depth) {
      if (depth > 3) return;
      const ks = Object.keys(n.kids || {}).filter(k => n.kids[k].kids);
      ks.forEach((k, i) => { const last = i === ks.length - 1; print(pre + (last ? '└───' : '├───') + dn(k, n.kids[k])); tree(n.kids[k], pre + (last ? '    ' : '│   '), depth + 1); });
    }
    function run(c) {
      const parts = c.split(/\s+/), cmd0 = parts[0] || '', cmd = cmd0.toLowerCase(), a = parts.slice(1).join(' ');
      if (/^[a-z]:$/i.test(cmd)) { const d = cmd.toUpperCase(); if (FS.kids[d] && FS.kids[d].kids) fsPath = [d]; else print(L('Устройство не готово.', 'The device is not ready.')); return; }
      switch (cmd) {
        case '': return;
        case 'help': case '/?': case 'помощь':
          print(L('Список команд:', 'Commands:'));
          ['CD        ' + L('смена папки', 'change folder'), 'CLS       ' + L('очистка экрана', 'clear the screen'), 'COLOR     ' + L('цвет текста и фона (например, color 0a)', 'text and background color (e.g. color 0a)'),
            'DATE/TIME ' + L('дата и время', 'date and time'), 'DIR       ' + L('содержимое папки', 'list folder'), 'ECHO      ' + L('вывести текст', 'print text'), 'EXIT      ' + L('выход', 'exit'),
            'IPCONFIG  ' + L('настройки сети', 'network settings'), 'PING      ' + L('проверка связи', 'check connection'), 'SHUTDOWN  ' + L('выключение (/s, /r, /l)', 'shut down (/s, /r, /l)'),
            'START     ' + L('запустить программу', 'start a program'), 'TITLE     ' + L('заголовок окна', 'window title'), 'TREE      ' + L('дерево папок', 'folder tree'),
            'VER       ' + L('версия системы', 'system version'), 'WHOAMI    ' + L('кто я', 'who am I'), 'METLA     ' + L('о Метле', 'about Metla')].forEach(s => print('  ' + s));
          print(''); print(L('Некоторые команды не указаны. Ищите сами', 'Some commands are not listed. Find them yourself'), '#888'); return;
        case 'cls': out.innerHTML = ''; return;
        case 'ver': case 'winver': print(L('Метла Windows [Версия 7.0.2026]', 'Metla Windows [Version 7.0.2026]')); return;
        case 'echo': print(a || L('Режим вывода команд на экран (ECHO) включён.', 'ECHO is on.')); return;
        case 'date': print(new Date().toLocaleDateString(EN ? 'en-US' : 'ru-RU')); return;
        case 'time': print(new Date().toLocaleTimeString(EN ? 'en-US' : 'ru-RU')); return;
        case 'whoami': print(L('metla-pc\\гость (и немножко Метла)', 'metla-pc\\guest (and a bit of Metla)')); return;
        case 'title': w.setTitle(a || 'cmd', a || 'cmd'); return;
        case 'color': {
          const map = '0123456789abcdef', pal = ['#000', '#000080', '#008000', '#008080', '#800000', '#800080', '#808000', '#c0c0c0', '#808080', '#00f', '#0f0', '#0ff', '#f00', '#f0f', '#ff0', '#fff'], s = (a || '07').toLowerCase();
          if (s.length === 2 && map.includes(s[0]) && map.includes(s[1]) && s[0] !== s[1]) { box.style.background = pal[map.indexOf(s[0])]; box.style.color = pal[map.indexOf(s[1])]; }
          else if (s.length === 1 && map.includes(s)) box.style.color = pal[map.indexOf(s)];
          else print(L('Использование: color 0a', 'Usage: color 0a'));
          return;
        }
        case 'dir': {
          const n = nodeAt(fsPath); print(' ' + L('Содержимое папки ', 'Directory of ') + promptStr().slice(0, -1)); print('');
          const ks = Object.keys(n.kids || {});
          ks.forEach(k => print(`20.11.2026  12:00    ${n.kids[k].kids ? '<DIR>         ' : '        1 337 '} ${dn(k, n.kids[k])}`));
          print(`               ${ks.length} ${L('объектов', 'items')}`); print('               ' + L('Свободно: 1,2 ГБ (срочно нужна Метла)', '1.2 GB free (Metla urgently needed)')); return;
        }
        case 'cd': case 'chdir': {
          if (!a) return print(promptStr().slice(0, -1));
          if (a === '..') { if (fsPath.length > 1) fsPath.pop(); return; }
          if (a === '\\' || a === '/') { fsPath = [fsPath[0]]; return; }
          const n = nodeAt(fsPath), key = Object.keys(n.kids || {}).find(k => k.toLowerCase() === a.toLowerCase() || (n.kids[k].en || '').toLowerCase() === a.toLowerCase());
          if (key && n.kids[key].kids) fsPath.push(key); else print(L('Системе не удаётся найти указанный путь.', 'The system cannot find the path specified.'));
          return;
        }
        case 'tree': print(promptStr().slice(0, -1)); tree(nodeAt(fsPath), '', 0); return;
        case 'ipconfig': print(L('Настройка протокола IP для Windows', 'Windows IP Configuration')); print(''); print(L('Адаптер беспроводной сети «Метла_5G»:', 'Wireless LAN adapter “Metla_5G”:')); print('   IPv4 . . . . . . . . : 192.168.0.7'); print(L('   Маска подсети  . . . : 255.255.255.0', '   Subnet Mask  . . . . : 255.255.255.0')); print(L('   Основной шлюз  . . . : 192.168.0.1 (роутер, который надо перезагрузить)', '   Default Gateway  . . : 192.168.0.1 (the router you need to reboot)')); return;
        case 'ping': {
          const host = a || 'metla-cleaners.web.app'; print(`${L('Обмен пакетами с', 'Pinging')} ${host}:`); let i = 0;
          const t = setInterval(() => {
            if (!W.includes(w)) return clearInterval(t);
            print(`${L('Ответ от', 'Reply from')} ${host}: ${L('время', 'time')}=${1 + Math.floor(Math.random() * 30)}${L('мс', 'ms')} TTL=57`);
            if (++i >= 4) { clearInterval(t); print(L('Пакетов: отправлено = 4, получено = 4, потеряно = 0, мусора = 0', 'Packets: Sent = 4, Received = 4, Lost = 0, Junk = 0')); }
          }, 500);
          return;
        }
        case 'tasklist': W.forEach(x => print(`${x.titleText().padEnd(40).slice(0, 40)} ${String(x.id).padStart(5)}`)); return;
        case 'start': if (!runCommand(a)) print(L(`Не удаётся найти «${a}».`, `Cannot find '${a}'.`)); return;
        case 'exit': close(w); return;
        case 'shutdown':
          if (/\/r/i.test(a)) shutdown('restart'); else if (/\/s/i.test(a)) shutdown('shut'); else if (/\/l/i.test(a)) shutdown('logoff');
          else print(L('Использование: shutdown /s | /r | /l', 'Usage: shutdown /s | /r | /l'));
          return;
        case 'format': {
          const d = (a || 'C:').toUpperCase().split(' ')[0];
          print(L(`ВНИМАНИЕ! Все данные на диске ${d} будут уничтожены!`, `WARNING, ALL DATA ON DRIVE ${d} WILL BE LOST!`));
          print(L('Продолжить форматирование (Y/N)?', 'Proceed with Format (Y/N)?'));
          mode = { ask: v => { if (['y', 'yes', 'д', 'да'].includes(v)) fakeFormat(d); else print(L('Форматирование отменено. Мудрое решение.', 'Format cancelled. Wise choice.')); } };
          return;
        }
        case 'bsod': bsod(); return;
        case 'matrix': matrix(); return;
        case 'hack':
          print(L('Режим хакера включён. Жмите любые клавиши. Esc — выход.', 'Hacker mode on. Mash any keys. Esc to exit.'), '#0f0');
          box.style.color = '#0f0'; mode = 'hack'; hackPre = el('div'); out.appendChild(hackPre); return;
        case 'sudo': print(L('Это не Linux. Но попытка засчитана.', 'This is not Linux. Nice try though.')); return;
        case 'rm': print(L('rm? Здесь так не принято. Для мусора есть Метла.', 'rm? We do not do that here. Metla handles the junk.')); return;
        case 'del': case 'erase': print(L('Удалять файлы вручную — прошлый век. Скачайте Метлу.', 'Deleting files by hand is so last century. Get Metla.')); return;
        case 'coffee': case 'кофе': print('HTTP 418: ' + L('я чайник', 'I’m a teapot')); return;
        case '42': print(L('Ответ найден. Осталось понять вопрос.', 'Answer found. Now figure out the question.')); return;
        case 'party': party(); print(L('Вечеринка!', 'Party!')); return;
        case 'sweep': sweep(); return;
        case 'joke': case 'шутка': joke(); return;
        case 'metla': case 'метла':
          print(METLA_ASCII, '#ffd75a'); print(L('Скачать: https://metla-cleaners.web.app/Metla-Setup.zip', 'Download: https://metla-cleaners.web.app/Metla-Setup.zip')); return;
        case 'hello': case 'hi': case 'привет': print(L('Привет! Наберите help.', 'Hi! Type help.')); return;
        default:
          if (runCommand(c)) return;
          print(L(`«${cmd0}» не является внутренней или внешней командой, исполняемой программой или пакетным файлом.`, `'${cmd0}' is not recognized as an internal or external command, operable program or batch file.`));
      }
    }
    w.exec = v => { print(promptStr() + v); run(v); setPr(); };
    w.onclose = () => { if (mxStop) mxStop(); };
  }
  function runCommand(c) {
    const s = String(c || '').trim().toLowerCase().replace(/\.exe$/, '');
    if (!s) return false;
    const map = { notepad: 'notepad', 'блокнот': 'notepad', write: 'notepad', calc: 'calc', 'калькулятор': 'calc', mspaint: 'paint', paint: 'paint', pbrush: 'paint',
      cmd: 'cmd', control: 'cp', explorer: 'computer', iexplore: 'ie', winver: 'sys', msinfo32: 'sys', 'sysdm.cpl': 'sys', 'desk.cpl': 'pers',
      metla: 'metla', 'метла': 'metla', winmine: 'mines', mines: 'mines', minesweeper: 'mines' };
    if (map[s]) { openApp(map[s]); return true; }
    if (s === 'regedit') { msg(L('Редактор реестра заблокирован Метлой. Ради вашего же блага.', 'Registry Editor is blocked by Metla. For your own good.'), { icon: 'warn', title: 'regedit' }); return true; }
    if (s === 'taskmgr') { msg(L(`Диспетчер задач\n\nОткрыто окон: ${W.length}\nЗагрузка ЦП: 7%\nМусора в памяти: 0 байт`, `Task Manager\n\nWindows open: ${W.length}\nCPU usage: 7%\nJunk in memory: 0 bytes`), { title: L('Диспетчер задач', 'Task Manager') }); return true; }
    if (s === 'bsod') { bsod(); return true; }
    if (/^format\b/.test(s)) { const w = openApp('cmd'); setTimeout(() => w && w.exec && w.exec(c.trim()), 120); return true; }
    if (/^rm\s+-rf/.test(s)) { msg(L('Это не Linux, но попытка засчитана.', 'This is not Linux, but nice try.'), { icon: 'warn' }); return true; }
    if (s === 'shutdown' || s === 'shutdown /s') { shutdown('shut'); return true; }
    if (s === 'shutdown /r') { shutdown('restart'); return true; }
    if (s === 'logoff') { shutdown('logoff'); return true; }
    if (/^https?:\/\//.test(s) || /^[\w-]+(\.[\w-]+)+(\/.*)?$/.test(s)) { openApp('ie', c.trim()); return true; }
    return false;
  }

  /* ── Интернет */
  function mkIE(w, url) {
    w.pre.innerHTML = '<div class="addr"><button class="nav bk" type="button">◀</button><button class="nav fw" type="button">▶</button><input class="inp url" style="flex:1"><button class="btn go" type="button" style="min-width:0">→</button></div>';
    w.body.innerHTML = '<div class="ie-page"></div><div class="status"><span class="st"></span></div>';
    const page = $('.ie-page', w.body), urlI = $('.url', w.pre), bk = $('.bk', w.pre), fw = $('.fw', w.pre);
    let hist = [], pos = -1; const HOME = 'about:home';
    function nav(u, push) {
      u = (u || HOME).trim();
      if (push !== false) { hist = hist.slice(0, pos + 1); hist.push(u); pos = hist.length - 1; }
      urlI.value = u; render(u); bk.disabled = pos <= 0; fw.disabled = pos >= hist.length - 1;
    }
    function render(u) {
      const s = u.toLowerCase(); clearInterval(w.ramT);
      if (s === HOME) {
        page.innerHTML = `${ico('i-globe')}<h2>${esc(L('Поиск в Интернете', 'Search the web'))}</h2><form class="row" style="justify-content:center"><input class="inp q" style="width:300px;max-width:60vw"><button class="btn" type="submit">${esc(L('Найти', 'Search'))}</button></form>
          <p>${esc(L('Популярное:', 'Popular:'))} <a data-u="metla-cleaners.web.app">metla-cleaners.web.app</a> · <a data-u="http://cats.example">${esc(L('котики', 'cats'))}</a> · <a data-u="http://download-more-ram.example">${esc(L('скачать оперативную память', 'download more RAM'))}</a></p>`;
        $('form', page).onsubmit = e => { e.preventDefault(); const q = $('.q', page).value.trim(); if (q) nav('search:' + q); };
      } else if (s.startsWith('search:')) {
        const q = u.slice(7);
        page.innerHTML = `<h2>${esc(L('Результаты поиска', 'Search results'))}: «${esc(q)}»</h2><p style="text-align:left;max-width:520px;margin:20px auto"><a data-u="metla-cleaners.web.app" style="font-size:15px">${esc(L('Метла — лучший ответ на вопрос', 'Metla — the best answer to'))} «${esc(q)}»</a><br><span style="color:#2a7a2a">metla-cleaners.web.app</span><br>${esc(L('Найден 1 результат за 0,00007 сек. Остальные результаты подмела Метла.', 'About 1 result (0.00007 sec). Metla swept the rest.'))}</p>`;
      } else if (s.includes('metla')) {
        page.innerHTML = `<img src="img/icon.png" alt="" style="width:96px"><h2>${esc(L('Вы уже здесь!', 'You are already here!'))}</h2><p>${esc(L('Этот сайт — и есть Метла. Откройте окно программы или скачайте установщик.', 'This site is Metla. Open the program window or download the installer.'))}</p><p><button class="btn" type="button" data-open="metla">${esc(L('Открыть «Метлу»', 'Open Metla'))}</button> <a class="btn def" href="Metla-Setup.zip" download>${esc(L('Скачать', 'Download'))}</a></p>`;
      } else if (s.includes('ram')) {
        page.innerHTML = `<h2>${esc(L('Скачать оперативную память', 'Download more RAM'))}</h2><p>${esc(L('Загрузка 16 ГБ ОЗУ…', 'Downloading 16 GB of RAM…'))}</p><div class="bar" style="max-width:360px;margin:10px auto"><i style="width:0"></i></div><p class="rt"></p>`;
        let p = 0; const bar = $('.bar i', page);
        w.ramT = setInterval(() => { p += 7; bar.style.width = Math.min(p, 100) + '%'; if (p >= 100) { clearInterval(w.ramT); $('.rt', page).textContent = L('Ошибка: оперативная память не пролезает в провод. Попробуйте Метлу — она освобождает место по-честному.', 'Error: the RAM does not fit through the cable. Try Metla — it frees up space honestly.'); S.err(); } }, 150);
      } else if (s.includes('cat') || s.includes('кот')) {
        page.innerHTML = `<h2>${esc(L('Котики загружаются…', 'Loading cats…'))}</h2><p>${esc(L('Кот лёг на клавиатуру. Загрузка отменена.', 'A cat lay down on the keyboard. Loading cancelled.'))}</p>`;
      } else {
        page.innerHTML = `<div style="text-align:left;max-width:560px;margin:0 auto"><h2>${esc(L('Не удаётся отобразить эту страницу', 'This page cannot be displayed'))}</h2><p>${esc(L('Возможные причины:', 'Most likely causes:'))}</p><ul><li>${esc(L('Нет подключения к Интернету.', 'You are not connected to the Internet.'))}</li><li>${esc(L('Сайт сейчас подметают.', 'The website is being swept right now.'))}</li><li>${esc(L('Вы ещё не скачали Метлу.', 'You have not downloaded Metla yet.'))}</li></ul><p><a data-u="about:home">${esc(L('Вернуться на домашнюю страницу', 'Go to the home page'))}</a></p></div>`;
      }
      $('.st', w.body).textContent = L('Готово', 'Done');
      w.setTitle(u + ' — Интернет', u + ' — Internet');
    }
    page.addEventListener('click', e => { const a = e.target.closest('[data-u]'); if (a) nav(a.dataset.u); });
    urlI.addEventListener('keydown', e => { if (e.key === 'Enter') nav(urlI.value); });
    $('.go', w.pre).onclick = () => nav(urlI.value);
    bk.onclick = () => { if (pos > 0) nav(hist[--pos], false); };
    fw.onclick = () => { if (pos < hist.length - 1) nav(hist[++pos], false); };
    w.reopen = u => nav(u);
    w.onclose = () => clearInterval(w.ramT);
    nav(url || HOME);
  }

  /* ── Просмотр фотографий */
  const PICS = [['img/clean.png', ['Метла — Очистка', 'Metla — Cleanup']], ['img/analyze.png', ['Метла — Анализ диска', 'Metla — Disk analysis']],
    ['img/programs.png', ['Метла — Программы', 'Metla — Programs']], ['img/protect.png', ['Метла — Защита', 'Metla — Protection']], ['img/clean-en.png', ['Metla — English', 'Metla — English']]];
  function mkViewer(w, src) {
    let i = 0, rot = 0, zoom = 1, slide = 0;
    w.body.innerHTML = `<div class="viewer"><div class="pic"><img alt=""></div><div class="vbar">
      <button type="button" data-v="prev">◀</button><button type="button" data-v="zin">＋</button><button type="button" data-v="zout">－</button>
      <button type="button" data-v="show" class="wide">${T('▶ Слайд-шоу', '▶ Slide show')}</button><button type="button" data-v="l">⟲</button><button type="button" data-v="r">⟳</button>
      <button type="button" data-v="del">✕</button><button type="button" data-v="next">▶</button></div></div>`;
    const img = $('img', w.body);
    const show = () => { img.src = PICS[i][0]; img.style.transform = `scale(${zoom}) rotate(${rot}deg)`; w.setTitle(PICS[i][1][0] + ' — Просмотр фотографий', PICS[i][1][1] + ' — Photo Viewer'); };
    const go = d => { i = (i + d + PICS.length) % PICS.length; rot = 0; zoom = 1; show(); };
    const set = s => { const k = PICS.findIndex(p => p[0] === s); i = k < 0 ? 0 : k; rot = 0; zoom = 1; show(); };
    $('.vbar', w.body).addEventListener('click', e => {
      const b = e.target.closest('[data-v]'); if (!b) return; const v = b.dataset.v;
      if (v === 'prev') go(-1); if (v === 'next') go(1);
      if (v === 'zin') { zoom = Math.min(4, zoom * 1.25); show(); } if (v === 'zout') { zoom = Math.max(.25, zoom / 1.25); show(); }
      if (v === 'l') { rot -= 90; show(); } if (v === 'r') { rot += 90; show(); }
      if (v === 'show') { if (slide) { clearInterval(slide); slide = 0; } else slide = setInterval(() => go(1), 2500); }
      if (v === 'del') msg(L('Удалить этот снимок?\nНет уж, он слишком красивый.', 'Delete this picture?\nNo way, it is too pretty.'), { icon: 'warn', title: L('Удаление', 'Delete') });
    });
    $('.pic', w.body).addEventListener('wheel', e => { e.preventDefault(); zoom = Math.min(4, Math.max(.25, zoom * (e.deltaY < 0 ? 1.1 : .9))); show(); }, { passive: false });
    w.onkey = e => { if (e.key === 'ArrowRight') { go(1); return true; } if (e.key === 'ArrowLeft') { go(-1); return true; } };
    w.reopen = s => set(s);
    w.onclose = () => clearInterval(slide);
    set(src);
  }

  /* ── Панель управления, персонализация, система, выполнить */
  function langDialog() {
    msg(L('Выберите язык интерфейса:', 'Choose the display language:'), { title: L('Язык', 'Language'),
      buttons: [['Русский', () => setLang(false), !EN], ['English', () => setLang(true), EN], [L('Отмена', 'Cancel')]] });
  }
  function soundDialog() {
    const w = msg('', { title: L('Звук', 'Sound'), html: `<label class="row"><input type="checkbox" class="sn"${S.on ? ' checked' : ''}> ${esc(L('Системные звуки', 'System sounds'))}</label><div class="row">${esc(L('Громкость', 'Volume'))} <input type="range" class="vr" min="0" max="100" value="${Math.round(S.vol * 100)}"></div>` });
    $('.sn', w.body).onchange = e => setSound(e.target.checked);
    $('.vr', w.body).oninput = e => setVol(e.target.value / 100);
  }
  function mkCP(w) {
    const items = [
      ['i-shield', ['Система и безопасность', 'System and Security'], ['Состояние компьютера, архивация (не нужна), Метла', 'Computer status, backup (not needed), Metla'], () => openApp('sys')],
      ['i-pers', ['Оформление и персонализация', 'Appearance and Personalization'], ['Тема, фон рабочего стола, цвет окон, заставка', 'Theme, desktop background, window color, screen saver'], () => openApp('pers')],
      ['i-globe', ['Часы, язык и регион', 'Clock, Language, and Region'], ['Смена языка интерфейса', 'Change display language'], langDialog],
      ['i-music', ['Оборудование и звук', 'Hardware and Sound'], ['Громкость и системные звуки', 'Volume and system sounds'], soundDialog],
      ['i-user', ['Учётные записи пользователей', 'User Accounts'], ['Гость — единственный и любимый', 'Guest — the one and only'], () => msg(L('Учётная запись: Гость\nПароль: не нужен — нам нечего скрывать.\nТип: администратор метлы', 'Account: Guest\nPassword: not needed — nothing to hide.\nType: broom administrator'), { title: L('Учётные записи', 'User Accounts') })],
      ['i-printer', ['Устройства и принтеры', 'Devices and Printers'], ['Принтер, как обычно, зажевал бумагу', 'The printer jammed the paper, as usual'], printerJoke],
      ['metla', ['Метла', 'Metla'], ['Очистка диска и защита от вирусов', 'Disk cleanup and virus protection'], () => openApp('metla')],
      ['i-cmd', ['Командная строка', 'Command Prompt'], ['Для настоящих хакеров', 'For real hackers'], () => openApp('cmd')],
    ];
    w.pre.innerHTML = `<div class="addr"><div class="crumbs">${ico('i-cp')}<i>▸</i>${T('Панель управления', 'Control Panel')}</div><input class="srch" type="search" data-en-ph="Search Control Panel" placeholder="Поиск в панели управления"></div>`;
    w.body.innerHTML = `<div class="pad" style="padding-bottom:0"><h2>${T('Настройка параметров компьютера', 'Adjust your computer’s settings')}</h2></div><div class="cp-grid">${items.map((it, i) => `<div class="cat" data-i="${i}">${ico(it[0])}<div><b>${T(...it[1])}</b><span>${T(...it[2])}</span></div></div>`).join('')}</div>`;
    w.body.addEventListener('click', e => { const c = e.target.closest('[data-i]'); if (c) items[+c.dataset.i][3](); });
    $('.srch', w.pre).oninput = e => { const q = e.target.value.toLowerCase(); $$('.cat', w.body).forEach(c => { c.hidden = q && !c.textContent.toLowerCase().includes(q); }); };
  }
  function setWall(id) { const c = $('#os').classList; c.remove('w2', 'w3', 'w4', 'w5'); if (id !== 'w1') c.add(id); store.set('wall', id); }
  function setTint(h) {
    TINT = h; store.set('tint', h);
    if (h) html.style.setProperty('--tint', h);
    W.forEach(w => w.el.classList.toggle('tinted', !!h));
  }
  function mkPers(w) {
    const walls = [['w1', ['Озеро', 'Lake']], ['w2', ['Холмы', 'Hills']], ['w3', ['Океан', 'Ocean']], ['w4', ['Ночь', 'Night']], ['w5', ['Альпы', 'Alps']]];
    const tints = [['', '#7ab8e8'], ['220', '#4a6fc2'], ['350', '#d0506a'], ['110', '#5bb04a'], ['280', '#9a62d0'], ['35', '#e0a030'], ['180', '#3cb0b0']];
    const curW = store.get('wall', 'w1');
    w.body.innerHTML = `<div class="pad">
      <h2>${T('Изменение изображения и звука на компьютере', 'Change the visuals and sounds on your computer')}</h2>
      <h4>${T('Фон рабочего стола', 'Desktop background')}</h4><div class="walls">${walls.map(x => `<div class="wthumb ${x[0]}${x[0] === curW ? ' on' : ''}" data-w="${x[0]}" title="${esc(L(...x[1]))}"></div>`).join('')}</div>
      <h4>${T('Тема', 'Theme')}</h4><div class="row"><label><input type="radio" name="th${w.id}" value="light"${html.dataset.theme !== 'dark' ? ' checked' : ''}> ${T('Светлая (Aero)', 'Light (Aero)')}</label><label><input type="radio" name="th${w.id}" value="dark"${html.dataset.theme === 'dark' ? ' checked' : ''}> ${T('Тёмная', 'Dark')}</label></div>
      <h4>${T('Цвет окон', 'Window color')}</h4><div class="tints">${tints.map(t => `<button type="button" data-t="${t[0]}" class="${t[0] === TINT ? 'on' : ''}" style="background:${t[1]}"></button>`).join('')}</div>
      <h4>${T('Заставка', 'Screen saver')}</h4><div class="row"><label><input type="checkbox" class="sv"${saverOn ? ' checked' : ''}> ${T('Звёздное небо', 'Starfield')}</label>
        <select class="inp svt">${[60, 120, 300].map(s => `<option value="${s}"${s === saverSec ? ' selected' : ''}>${s / 60} ${L('мин', 'min')}</option>`).join('')}</select><button class="btn svp" type="button">${T('Просмотр', 'Preview')}</button></div>
      <h4>${T('Звуки и язык', 'Sounds and language')}</h4><div class="row"><label><input type="checkbox" class="snd"${S.on ? ' checked' : ''}> ${T('Системные звуки', 'System sounds')}</label>
        <button class="btn" type="button" data-l="ru">Русский</button><button class="btn" type="button" data-l="en">English</button></div></div>`;
    const b = w.body;
    b.addEventListener('click', e => {
      const wt = e.target.closest('[data-w]'); if (wt) { setWall(wt.dataset.w); $$('.wthumb', b).forEach(x => x.classList.toggle('on', x === wt)); }
      const tt = e.target.closest('[data-t]'); if (tt) { setTint(tt.dataset.t); $$('.tints button', b).forEach(x => x.classList.toggle('on', x === tt)); }
      const ll = e.target.closest('[data-l]'); if (ll) setLang(ll.dataset.l === 'en');
    });
    $$(`input[name=th${w.id}]`, b).forEach(r => { r.onchange = () => setTheme(r.value); });
    $('.sv', b).onchange = e => { saverOn = e.target.checked; store.set('saver', saverOn ? '1' : '0'); };
    $('.svt', b).onchange = e => { saverSec = +e.target.value; store.set('saverT', saverSec); };
    $('.svp', b).onclick = () => setTimeout(startSaver, 200);
    $('.snd', b).onchange = e => setSound(e.target.checked);
  }
  const bootTime = Date.now();
  function mkSys(w) {
    const rows = [['Оценка', 'Rating', '<a class="score">7,9 — Индекс производительности Метлы</a>', '<a class="score">7.9 — Metla Experience Index</a>'],
      ['Процессор', 'Processor', 'Метла Duo CPU @ 7,00 ГГц (2 прутика)', 'Metla Duo CPU @ 7.00 GHz (2 twigs)'],
      ['Установленная память (ОЗУ)', 'Installed memory (RAM)', '640 КБ (этого должно хватить всем)', '640 KB (ought to be enough for anybody)'],
      ['Тип системы', 'System type', '64-разрядная, 128-прутиковая', '64-bit, 128-twig'],
      ['Перо и сенсорный ввод', 'Pen and Touch', 'Только метла', 'Broom only'],
      ['Имя компьютера', 'Computer name', 'METLA-PC', 'METLA-PC'],
      ['Активация Windows', 'Windows activation', 'Активация выполнена. Мусор деактивирован.', 'Windows is activated. Junk is deactivated.'],
      ['Время работы', 'Uptime', '<span class="up"></span>', '<span class="up"></span>']];
    w.body.innerHTML = `<div class="pad"><h2>${T('Просмотр основных сведений о вашем компьютере', 'View basic information about your computer')}</h2>
      <div class="row" style="gap:18px;margin:12px 0"><svg class="syslogo" viewBox="-6 0 106 100"><use href="#winlogo"/></svg><div><div style="font:300 24px 'Segoe UI',sans-serif">Windows 7</div><div>Метла Edition · Service Pack ∞</div><div class="meta">${T('© Метла, 2026. Все права подметены.', '© Metla, 2026. All rights swept.')}</div></div></div>
      <table class="list-tbl">${rows.map(r => `<tr><td style="color:var(--muted);width:40%">${T(r[0], r[1])}</td><td>${EN ? r[3] : r[2]}</td></tr>`).join('')}</table>
      <div class="row" style="justify-content:flex-end;margin-top:14px"><button class="btn def ok" type="button">${T('ОК', 'OK')}</button></div></div>`;
    $('.ok', w.body).onclick = () => close(w);
    $('.score', w.body).onclick = () => msg(L('Метла оценила ваш компьютер на 7,9 из 7,9.\nМы не льстим, мы подметаем.', 'Metla rated your computer 7.9 out of 7.9.\nWe do not flatter, we sweep.'), { title: L('Оценка', 'Rating') });
    const up = () => { const s = Math.floor((Date.now() - bootTime) / 1000); $('.up', w.body).textContent = `${Math.floor(s / 3600)}:${String(Math.floor(s / 60) % 60).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`; };
    up(); const t = setInterval(up, 1000); w.onclose = () => clearInterval(t);
    w.refresh = () => { /* перерисовка при смене языка */ };
  }
  function mkRun(w) {
    w.body.innerHTML = `<div class="dlg"><div class="msg">${ico('i-run')}<div style="flex:1">${T('Введите имя программы, папки, документа или ресурса Интернета, и Windows откроет их.', 'Type the name of a program, folder, document, or Internet resource, and Windows will open it for you.')}
      <div class="row"><span>${T('Открыть:', 'Open:')}</span><input class="inp" style="flex:1" value="${esc(store.get('run', ''))}"></div></div></div>
      <div class="btns"><button class="btn def ok" type="button">${T('ОК', 'OK')}</button><button class="btn cn" type="button">${T('Отмена', 'Cancel')}</button><button class="btn br" type="button">${T('Обзор...', 'Browse...')}</button></div></div>`;
    const inp = $('input', w.body);
    const ok = () => {
      const v = inp.value.trim(); if (!v) return; store.set('run', v); close(w);
      if (!runCommand(v)) msg(L(`Не удаётся найти «${v}». Проверьте, правильно ли указано имя, и повторите попытку.`, `Windows cannot find '${v}'. Make sure you typed the name correctly, and then try again.`), { icon: 'err', title: v });
    };
    $('.ok', w.body).onclick = ok; $('.cn', w.body).onclick = () => close(w); $('.br', w.body).onclick = () => openApp('computer');
    inp.addEventListener('keydown', e => { if (e.key === 'Enter') ok(); if (e.key === 'Escape') close(w); });
    w.el.style.height = 'auto';
    w.el.style.left = '8px'; w.el.style.top = Math.max(0, innerHeight - 40 - 220) + 'px';
    setTimeout(() => { inp.focus(); inp.select(); }, 50);
  }

  /* ═══════════ запуск */
  function initDesktop() {
    deskInit = true;
    buildStart(); $('#icons').innerHTML = ''; ICONS.forEach(ic => { ic.el = makeIconEl(ic); $('#icons').appendChild(ic.el); });
    layoutIcons(true); initTray(); initGadgets(); setWall(store.get('wall', 'w1')); setTint(TINT); updVolIcon();
    renderTasks(); tick(); setInterval(tick, 1000);
    const os = $('#os');
    os.addEventListener('pointerdown', e => {
      if (e.target !== $('#icons') && e.target !== os) return;
      if (e.button !== 0) return;
      closeMenus(); closeStart(); closePops(); selIcons([]); unfocusAll();
      const sx = e.clientX, sy = e.clientY, band = el('div', 'band'); os.appendChild(band);
      const mv = m => {
        const x = Math.min(sx, m.clientX), y = Math.min(sy, m.clientY), bw = Math.abs(m.clientX - sx), bh = Math.abs(m.clientY - sy);
        Object.assign(band.style, { left: x + 'px', top: y + 'px', width: bw + 'px', height: bh + 'px' });
        ICONS.forEach(ic => { const r = ic.el.getBoundingClientRect(); ic.el.classList.toggle('sel', r.right > x && r.left < x + bw && r.bottom > y && r.top < y + bh); });
      };
      const up = () => { band.remove(); removeEventListener('pointermove', mv); removeEventListener('pointerup', up); };
      addEventListener('pointermove', mv); addEventListener('pointerup', up);
    });
    os.addEventListener('contextmenu', e => {
      if (e.target === $('#icons') || e.target === os) { e.preventDefault(); deskMenu(e.clientX, e.clientY); }
      else if (e.target.closest('#taskbar')) {
        e.preventDefault();
        menu([{ t: L('Окна каскадом', 'Cascade windows'), f: () => W.filter(x => !x.min).forEach((x, i) => { x.el.classList.remove('max'); x.el.style.left = 40 + i * 30 + 'px'; x.el.style.top = 20 + i * 30 + 'px'; focus(x); }) },
          { t: L('Показать рабочий стол', 'Show the desktop'), f: showDesktop }, { t: L('Диспетчер задач', 'Task Manager'), f: () => runCommand('taskmgr') }, '-',
          { t: L('Свойства', 'Properties'), f: () => openApp('pers') }], e.clientX, e.clientY, { up: true });
      }
    });
    setInterval(() => {
      if (state !== 'desk') return;
      junk += Math.random() * 25;
    }, 2000);
  }
  function afterLogin() {
    // ?open=calc,mines,start — какие окна открыть (для скриншотов и ссылок), иначе окно «Метла»
    const q = new URLSearchParams(location.search), op = q.get('open');
    if (q.get('theme') === 'dark' || q.get('theme') === 'light') setTheme(q.get('theme'));
    if (/^w[1-5]$/.test(q.get('wall') || '')) setWall(q.get('wall'));
    if (op) setTimeout(() => op.split(',').forEach(a => a === 'start' ? toggleStart() : a.startsWith('metla:') ? openApp('metla', a.slice(6)) : openApp(a)), 300);
    else setTimeout(() => openApp('metla'), 300);
    setTimeout(() => balloon(L('Диск C: почти заполнен', 'Drive C: is almost full'), L('Осталось 1,2 ГБ. Освободите место с помощью Метлы — щёлкните здесь.', '1.2 GB left. Free up space with Metla — click here.'), () => openApp('metla', 'download'), 'i-sysdrive'), 4000);
    setTimeout(() => { if (state === 'desk') balloon(L('Доступны обновления Windows', 'Windows updates are available'), L('Важных обновлений: 9000. Щёлкните, чтобы установить.', 'Important updates: 9000. Click to install.'), () => updatePrank(false), 'i-shield'); }, 90000);
  }

  /* клавиатура: секреты и горячие клавиши */
  const KONAMI = ['arrowup', 'arrowup', 'arrowdown', 'arrowdown', 'arrowleft', 'arrowright', 'arrowleft', 'arrowright', 'b', 'a'];
  let kbuf = [], wbuf = '';
  document.addEventListener('keydown', e => {
    const k = ({ 'и': 'b', 'ф': 'a' })[e.key.toLowerCase()] || e.key.toLowerCase();
    kbuf = kbuf.concat(k).slice(-10);
    if (state === 'desk' && kbuf.join() === KONAMI.join()) { kbuf = []; party(); }
    if (state === 'boot' && e.key === 'Delete' && biosOut) biosOut.insertAdjacentHTML('beforeend', esc(L('SETUP: настраивать нечего — всё и так идеально.', 'SETUP: nothing to configure — everything is already perfect.')) + '\n');
    if (state !== 'desk') { if (e.key === 'Escape' && state === 'boot') skipIntro(); return; }
    if (e.key === 'Escape') { closeMenus(); closeStart(); closePops(); }
    if (e.target.closest && e.target.closest('input,textarea,select')) return;
    if (active && !active.min && active.onkey && active.onkey(e) === true) { e.preventDefault(); return; }
    if (e.key.length === 1) {
      wbuf = (wbuf + e.key.toLowerCase()).slice(-5);
      if (wbuf === 'metla' || wbuf === 'метла') { wbuf = ''; rain(); S.chime(); }
    }
    if (!active) {
      const sel = selected();
      if (e.key === 'Enter' && sel.length) sel.forEach(openIcon);
      if (e.key === 'Delete' && sel.length) askDelete(sel);
      if (e.key === 'F2' && sel.length) { e.preventDefault(); renameIcon(sel[0]); }
      if (e.key === 'F5') { e.preventDefault(); refreshDesk(); }
    }
  });
  document.addEventListener('pointerdown', e => {
    if (!e.target.closest('.menu')) closeMenus();
    if (!e.target.closest('#start') && !e.target.closest('#orb')) closeStart();
    if (!e.target.closest('.tpop') && !e.target.closest('.tray')) closePops();
  }, true);
  document.addEventListener('click', e => {
    const o = e.target.closest('[data-open]'); if (o && state === 'desk') { e.preventDefault(); openApp(o.dataset.open); }
    const l = e.target.closest('[data-lang]'); if (l) { e.preventDefault(); setLang(!EN); }
    const a = e.target.closest('a[href$="Metla-Setup.zip"]');
    if (a && state === 'desk') setTimeout(() => balloon(L('Загрузка началась', 'Download started'), L('Metla-Setup.zip (0,4 МБ). Распакуйте архив и запустите Metla-Setup.exe.', 'Metla-Setup.zip (0.4 MB). Extract it and run Metla-Setup.exe.'), null, 'i-dl'), 300);
  });

  // сцена
  applyLang(document);
  syncBtns();
  $('#scr').innerHTML = LAYERS() + '<div id="crtfx"></div>' + `<button id="bootskip" type="button" hidden>${T('Пропустить загрузку', 'Skip')}</button>`;
  $('#bootskip').onclick = skipIntro;
  addEventListener('resize', () => { if (deskInit) layoutIcons(false); });
  langHooks.push(renderTasks, tick, () => { if (deskInit) { renderStartList(($('#start .st-search input') || {}).value || ''); updJunk(); } }, refreshAll);
  if (/[?&#](skip|desktop)/.test(location.search + location.hash)) skipIntro(); else bootFull();
})();
