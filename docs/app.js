(() => {
    const REPO = 'dimaladno/DLLauncher';
    const API_URL = `https://api.github.com/repos/${REPO}/releases/latest`;
    const $ = (id) => document.getElementById(id);
    const root = document.documentElement;
    const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const fine = matchMedia('(hover: hover) and (pointer: fine)').matches;

    if (location.search.includes('static')) {
        const st = document.createElement('style');
        st.textContent = '*{animation-duration:.001ms!important;transition-duration:.001ms!important}.hero-anim,.reveal{opacity:1!important;transform:none!important}html{scroll-behavior:auto!important}';
        document.head.appendChild(st);
        document.querySelectorAll('.hero-anim,.reveal').forEach(el => el.classList.add('is-visible'));
    }

    // 1. Toast helper
    const toast = $('toast');
    let toastTimer;
    function showToast(msg) {
        if (!toast) return;
        toast.textContent = msg;
        toast.classList.add('show');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toast.classList.remove('show'), 2200);
    }

    // 2. Scroll progress, navbar, parallax & reveals
    const nav = $('navbar'), prog = $('scrollProgress'), voxelBg = $('stageVoxel');
    function onScroll() {
        const y = window.scrollY;
        const max = document.documentElement.scrollHeight - window.innerHeight;
        if (prog) prog.style.transform = `scaleX(${max > 0 ? Math.min(1, y / max) : 0})`;
        nav?.classList.toggle('is-scrolled', y > 24);
        if (!reduce && voxelBg && y < window.innerHeight * 1.4) {
            voxelBg.style.transform = `translate3d(0, ${y * 0.14}px, 0)`;
        }
    }
    window.addEventListener('scroll', onScroll, { passive: true });
    onScroll();

    if ('IntersectionObserver' in window) {
        const revealObs = new IntersectionObserver((entries) => {
            entries.forEach(entry => {
                if (entry.isIntersecting) {
                    entry.target.classList.add('is-visible');
                    revealObs.unobserve(entry.target);
                }
            });
        }, { threshold: 0.08, rootMargin: '0px 0px -30px 0px' });
        document.querySelectorAll('.reveal').forEach(el => revealObs.observe(el));

        const navLinks = [...document.querySelectorAll('.nav-link[data-section]')];
        const sections = navLinks.map(l => $(l.dataset.section));
        const spy = new IntersectionObserver((entries) => {
            entries.forEach(entry => {
                if (entry.isIntersecting) {
                    const idx = sections.indexOf(entry.target);
                    navLinks.forEach((l, i) => l.classList.toggle('is-active', i === idx));
                }
            });
        }, { rootMargin: '-40% 0px -50% 0px' });
        sections.forEach(s => s && spy.observe(s));
    } else {
        document.querySelectorAll('.reveal').forEach(el => el.classList.add('is-visible'));
    }

    // 3. Ambient voxel particles
    const canvas = $('voxelCanvas');
    if (canvas && !reduce) {
        const ctx = canvas.getContext('2d');
        let w = 0, h = 0;
        const particles = [];
        const resize = () => { w = canvas.width = window.innerWidth; h = canvas.height = window.innerHeight; };
        resize();
        window.addEventListener('resize', resize, { passive: true });
        const cols = ['56,189,248', '129,140,248', '94,234,212'];
        const spawn = (rndY = false) => ({
            x: Math.random() * w, y: rndY ? Math.random() * h : h + 16,
            size: Math.random() * 2.1 + 0.9, vy: Math.random() * 0.38 + 0.14,
            vx: (Math.random() - 0.5) * 0.2, alpha: Math.random() * 0.45 + 0.14,
            phase: Math.random() * Math.PI * 2, rgb: cols[Math.floor(Math.random() * cols.length)]
        });
        for (let i = 0; i < 40; i++) particles.push(spawn(true));
        (function tick() {
            ctx.clearRect(0, 0, w, h);
            for (let i = 0; i < particles.length; i++) {
                const p = particles[i];
                p.y -= p.vy; p.phase += 0.018; p.x += p.vx + Math.sin(p.phase) * 0.16;
                if (p.y < -16) particles[i] = spawn(false);
                ctx.fillStyle = `rgba(${p.rgb},${(p.alpha * (0.55 + 0.45 * Math.sin(p.phase * 1.6))).toFixed(3)})`;
                ctx.fillRect(p.x, p.y, p.size, p.size);
            }
            requestAnimationFrame(tick);
        })();
    }

    // 4. 3D Skin Engine + Full 7-Tab Launcher Simulator
    const skinEngine = window.DLSkin3D?.mount('skin3dCanvas');
    const liveLauncher = $('heroTiltFrame');
    const shared3D = $('llShared3D');
    const consoleOut = $('llConsoleOut');

    function appendLog(line) {
        if (!consoleOut) return;
        consoleOut.textContent += `\n${line}`;
        consoleOut.scrollTop = consoleOut.scrollHeight;
    }

    // Theme switching (syncs top pill, settings tab buttons, bottom dots & 3D voxel pedestal)
    const THEME_KEYS = ['midnight', 'borealis', 'crimson', 'sakura', 'emerald', 'gold', 'amethyst'];
    const THEME_NAMES = {
        midnight: 'Obsidian Prism', borealis: 'Borealis', crimson: 'Cyber Crimson',
        sakura: 'Sakura Noir', emerald: 'Emerald Void', gold: 'Obsidian Gold', amethyst: 'Amethyst Noir'
    };
    let activeThemeIdx = 0;

    function applyTheme(key) {
        if (!key || !THEME_NAMES[key]) return;
        activeThemeIdx = Math.max(0, THEME_KEYS.indexOf(key));
        const palette = skinEngine?.setTheme(key);
        if (palette && liveLauncher) {
            liveLauncher.style.setProperty('--ll-accent', palette.accent);
            liveLauncher.style.setProperty('--ll-accent2', palette.accent2);
            liveLauncher.style.setProperty('--ll-bg1', palette.bg1);
            liveLauncher.style.setProperty('--ll-bg2', palette.bg2);
            root.style.setProperty('--hero-glow', palette.glow);
        }
        if ($('llThemeBadge')) $('llThemeBadge').textContent = THEME_NAMES[key];
        document.querySelectorAll('#heroQuickThemes .qt-dot').forEach(d => d.classList.toggle('is-active', d.dataset.theme === key));
        document.querySelectorAll('#llSettingsThemes button').forEach(b => b.classList.toggle('is-on', b.dataset.theme === key));
        appendLog(`[Themes] Применена тема «${THEME_NAMES[key]}»`);
    }

    document.querySelectorAll('#heroQuickThemes .qt-dot, #llSettingsThemes button').forEach(el => {
        el.addEventListener('click', () => applyTheme(el.dataset.theme));
    });
    const cycleTheme = () => applyTheme(THEME_KEYS[(activeThemeIdx + 1) % THEME_KEYS.length]);
    $('btnCycleThemeTop')?.addEventListener('click', cycleTheme);
    $('llThemeDot')?.addEventListener('click', cycleTheme);

    // Tab Navigation across all 7 launcher screens
    const TAB_TITLES = {
        play: '', mods: 'Моды и сборки', skins: 'Гардероб 3D-скинов',
        accounts: 'Аккаунты', server: 'Локальный сервер', console: 'Консоль', settings: 'Настройки'
    };

    function switchTab(tab) {
        if (!tab) return;
        document.querySelectorAll('.ll-rail [data-tab]').forEach(b => {
            b.classList.toggle('is-active', b.dataset.tab === tab);
        });
        document.querySelectorAll('.ll-view[data-view]').forEach(v => {
            v.classList.toggle('is-active', v.dataset.view === tab);
        });
        if ($('llSectionTitle')) $('llSectionTitle').textContent = TAB_TITLES[tab] || '';
        if (shared3D) {
            shared3D.dataset.mode = tab === 'play' ? 'play' : (tab === 'skins' ? 'skins' : 'hidden');
            setTimeout(() => skinEngine?.resize(), 60);
        }
    }

    const qTab = new URLSearchParams(location.search).get('tab'); if (qTab) switchTab(qTab);
    document.querySelectorAll('[data-tab], [data-nav-jump]').forEach(btn => {
        btn.addEventListener('click', () => switchTab(btn.dataset.tab || btn.dataset.navJump));
    });

    // Skins controls (shared between Home & Skins tab)
    const skinsOrder = [['shadow', 'Reaper'], ['prism', 'Prism'], ['crimson', 'Ronin'], ['sentinel', 'Sentinel']];
    function selectSkin(key) {
        const idx = skinsOrder.findIndex(x => x[0] === key);
        if (idx >= 0) {
            skinEngine?.setSkin(key);
            if ($('lblSkinName')) $('lblSkinName').textContent = skinsOrder[idx][1];
            document.querySelectorAll('.ll-skin-card').forEach(c => c.classList.toggle('is-on', c.dataset.skin === key));
            appendLog(`[SkinEngine] Надет скин: ${skinsOrder[idx][1]}`);
        }
    }
    let skinCursor = 0;
    $('btnSkinNext')?.addEventListener('click', () => {
        skinCursor = (skinCursor + 1) % skinsOrder.length;
        selectSkin(skinsOrder[skinCursor][0]);
    });
    document.querySelectorAll('.ll-skin-card').forEach(card => {
        card.addEventListener('click', () => {
            skinCursor = Math.max(0, skinsOrder.findIndex(x => x[0] === card.dataset.skin));
            selectSkin(card.dataset.skin);
        });
    });

    $('btnSkinWalk')?.addEventListener('click', (e) => {
        const on = skinEngine?.toggleWalk();
        e.currentTarget.classList.toggle('is-on', !!on);
    });
    $('btnSkinSpin')?.addEventListener('click', (e) => {
        const on = skinEngine?.toggleSpin();
        e.currentTarget.classList.toggle('is-on', !!on);
    });
    $('btnCamFront')?.addEventListener('click', () => { skinEngine?.setAngle(0, -0.06); $('btnSkinSpin')?.classList.remove('is-on'); });
    $('btnCamBack')?.addEventListener('click', () => { skinEngine?.setAngle(Math.PI, -0.08); $('btnSkinSpin')?.classList.remove('is-on'); });
    $('btnCam360')?.addEventListener('click', () => { const on = skinEngine?.setSpin(true); $('btnSkinSpin')?.classList.toggle('is-on', !!on); });
    $('btnModelClassic')?.addEventListener('click', () => {
        skinEngine?.setSlim(false);
        $('btnModelClassic')?.classList.add('is-on');
        $('btnModelSlim')?.classList.remove('is-on');
    });
    $('btnModelSlim')?.addEventListener('click', () => {
        skinEngine?.setSlim(true);
        $('btnModelSlim')?.classList.add('is-on');
        $('btnModelClassic')?.classList.remove('is-on');
    });

    // Home Profile / Version / Loader / Play controls
    const profiles = [
        { name: 'DL Space', ver: '26.2', loader: 'Fabric' },
        { name: 'PvP Arena', ver: '1.21.4', loader: 'Fabric' },
        { name: 'Create Tech', ver: '1.20.1', loader: 'Forge' }
    ];
    let profIdx = 0;
    $('btnCycleProfile')?.addEventListener('click', () => {
        profIdx = (profIdx + 1) % profiles.length;
        const p = profiles[profIdx];
        if ($('lblProfileName')) $('lblProfileName').textContent = p.name;
        if ($('llVersionText')) $('llVersionText').textContent = p.ver;
        if ($('dockVerVal')) $('dockVerVal').textContent = `${p.ver} ▾`;
        if ($('llLoaderText')) $('llLoaderText').textContent = p.loader;
        if ($('dockLoaderVal')) $('dockLoaderVal').innerHTML = `<i class="ll-loader-dot-sm"></i>${p.loader} ▾`;
    });

    const versOrder = ['26.2', '1.21.4', '1.20.1', '1.16.5'];
    let verIdx = 0;
    $('btnCycleVer')?.addEventListener('click', () => {
        verIdx = (verIdx + 1) % versOrder.length;
        const v = versOrder[verIdx];
        if ($('llVersionText')) $('llVersionText').textContent = v;
        if ($('dockVerVal')) $('dockVerVal').textContent = `${v} ▾`;
    });

    const loadersOrder = ['Fabric', 'NeoForge', 'Forge', 'OptiFine', 'Vanilla'];
    let loaderIdx = 0;
    $('btnCycleLoader')?.addEventListener('click', () => {
        loaderIdx = (loaderIdx + 1) % loadersOrder.length;
        const l = loadersOrder[loaderIdx];
        if ($('llLoaderText')) $('llLoaderText').textContent = l;
        if ($('dockLoaderVal')) $('dockLoaderVal').innerHTML = `<i class="ll-loader-dot-sm"></i>${l} ▾`;
    });

    let demoLaunching = false;
    $('btnDemoPlay')?.addEventListener('click', () => {
        if (demoLaunching) return;
        demoLaunching = true;
        const wrap = $('llProgressWrap'), fill = $('llProgressFill'), msg = $('llProgressMsg'), lbl = $('lblDemoPlay');
        if (wrap) wrap.hidden = false;
        if (lbl) lbl.textContent = 'ЗАПУСК…';
        appendLog('[Launch] Подготовка среды Java 25 и библиотек...');

        const steps = [[28, 'Проверка Java 25…'], [62, 'Синхронизация модов и скин-сервера…'], [100, 'Minecraft запущен ✓']];
        steps.forEach(([pct, text], i) => {
            setTimeout(() => {
                if (fill) fill.style.width = `${pct}%`;
                if (msg) msg.textContent = text;
                if (pct === 100) {
                    if ($('llLaunchStatus')) $('llLaunchStatus').textContent = '● В игре';
                    appendLog('[Launch] Клиент Minecraft успешно запущен ✓');
                    setTimeout(() => {
                        demoLaunching = false;
                        if (wrap) wrap.hidden = true;
                        if (fill) fill.style.width = '0%';
                        if (lbl) lbl.textContent = '▶ ИГРАТЬ';
                        if ($('llLaunchStatus')) $('llLaunchStatus').textContent = '';
                    }, 1700);
                }
            }, i * 480);
        });
    });

    // TAB 2: Interactive Mods Hub
    const MODS_DATA = {
        mods: [
            { id: 'sodium', name: 'Sodium', desc: 'Рекордный FPS boost для Minecraft • Modrinth', installed: true },
            { id: 'iris', name: 'Iris Shaders', desc: 'Совместимые шейдеры вместе с Sodium', installed: false },
            { id: 'lithium', name: 'Lithium', desc: 'Оптимизация физики и тиков мира', installed: true },
            { id: 'entitycull', name: 'Entity Culling', desc: 'Отсечение скрытых мобов и сущностей', installed: false }
        ],
        shaders: [
            { id: 'comp', name: 'Complementary Reimagined', desc: 'Сбалансированные атмосферные шейдеры', installed: false },
            { id: 'bsl', name: 'BSL Shaders', desc: 'Мягкое освещение и вода для любых ПК', installed: true },
            { id: 'photon', name: 'Photon Shader', desc: 'Объёмные облака и высокий FPS', installed: false }
        ],
        packs: [
            { id: 'fpspack', name: 'DL Ultra FPS (.dlpack)', desc: 'Sodium + Lithium + FerriteCore • 4 мода', installed: true },
            { id: 'cozy', name: 'Ванилла+ Cozy (.dlpack)', desc: 'Уютные QOL-улучшения и мини-карта', installed: false },
            { id: 'create', name: 'Технологии Create (.dlpack)', desc: 'Инженерные механизмы, поезда и заводы', installed: false }
        ]
    };
    let activeModCat = 'mods';

    function renderMods() {
        const list = $('llModsList');
        if (!list) return;
        list.innerHTML = '';
        MODS_DATA[activeModCat].forEach(item => {
            const row = document.createElement('div');
            row.className = 'll-mod-row';
            row.innerHTML = `<div class="ll-mod-info"><strong>${item.name}</strong><span>${item.desc}</span></div>` +
                `<button type="button" class="${item.installed ? 'll-mini-btn is-on' : 'll-mini-cta'}">${item.installed ? '✓ Установлен' : 'Установить'}</button>`;
            row.querySelector('button').addEventListener('click', () => {
                item.installed = !item.installed;
                renderMods();
                showToast(item.installed ? `${item.name} установлен ✓` : `${item.name} удалён`);
                appendLog(`[Mods] ${item.name}: ${item.installed ? 'установлен' : 'удалён'}`);
            });
            list.appendChild(row);
        });
    }
    renderMods();

    document.querySelectorAll('[data-mod-cat]').forEach(btn => {
        btn.addEventListener('click', () => {
            activeModCat = btn.dataset.modCat;
            document.querySelectorAll('[data-mod-cat]').forEach(b => b.classList.toggle('is-on', b === btn));
            renderMods();
        });
    });

    $('btnFpsBoost')?.addEventListener('click', () => {
        MODS_DATA.mods.forEach(m => { m.installed = true; });
        activeModCat = 'mods';
        document.querySelectorAll('[data-mod-cat]').forEach(b => b.classList.toggle('is-on', b.dataset.modCat === 'mods'));
        renderMods();
        showToast('FPS Boost (4 мода) установлен в профиль ✓');
        appendLog('[Mods] Набор FPS Boost (Sodium, Iris, Lithium, Entity Culling) установлен.');
    });

    $('btnExportPack')?.addEventListener('click', () => {
        showToast('Сборка экспортирована в DL_Space.dlpack ✓');
        appendLog('[Modpack] Упакован файл DL_Space.dlpack (SHA-256 проверен).');
    });

    // TAB 4: Interactive Accounts + DL_XXXXXXXXX Generator
    const accounts = [
        { nick: 'dimaladno', type: 'Ely.by', active: true },
        { nick: 'DL_916808093', type: 'Offline', active: false }
    ];

    function renderAccounts() {
        const box = $('llAccList');
        if (!box) return;
        box.innerHTML = '';
        accounts.forEach((acc, i) => {
            const row = document.createElement('div');
            row.className = 'll-acc-row' + (acc.active ? ' is-active' : '');
            row.innerHTML = `<div class="ll-acc-left"><span class="ll-acc-badge">${acc.type}</span><strong>${acc.nick}</strong></div>` +
                `<button type="button" class="${acc.active ? 'll-mini-btn is-on' : 'll-mini-cta'}">${acc.active ? '✓ Активен' : 'Выбрать'}</button>`;
            row.querySelector('button').addEventListener('click', () => {
                accounts.forEach((a, j) => { a.active = j === i; });
                if ($('llRailAvatar')) $('llRailAvatar').textContent = acc.nick.slice(0, 2).toUpperCase();
                renderAccounts();
                showToast(`Активный аккаунт: ${acc.nick}`);
                appendLog(`[Auth] Переключён аккаунт → ${acc.nick} (${acc.type})`);
            });
            box.appendChild(row);
        });
    }
    renderAccounts();

    $('btnGenDlNick')?.addEventListener('click', () => {
        const num = Math.floor(100000000 + Math.random() * 899999999);
        const nick = `DL_${num}`;
        accounts.forEach(a => { a.active = false; });
        accounts.push({ nick, type: 'Offline', active: true });
        if ($('llRailAvatar')) $('llRailAvatar').textContent = 'DL';
        renderAccounts();
        showToast(`Создан профиль ${nick} ✓`);
        appendLog(`[Auth] Сгенерирован новый профиль ${nick}`);
    });

    // TAB 5: Local Server Controls
    let srvRunning = false;
    let srvCore = 'Paper';
    document.querySelectorAll('#srvCoreBar [data-core]').forEach(b => {
        b.addEventListener('click', () => {
            srvCore = b.dataset.core;
            document.querySelectorAll('#srvCoreBar [data-core]').forEach(x => x.classList.toggle('is-on', x === b));
        });
    });

    $('btnToggleServer')?.addEventListener('click', (e) => {
        srvRunning = !srvRunning;
        const st = $('srvStatusText'), log = $('srvLogBox');
        if (srvRunning) {
            e.currentTarget.textContent = '■ Остановить сервер';
            if (st) { st.textContent = `Онлайн • ${srvCore} 1.21.4 • TPS 20.0 • localhost:25565`; st.style.color = '#34D399'; }
            if (log) log.textContent = `[Server] Запуск ${srvCore} 1.21.4 на порту 25565...\n[Server] Мир загружен за 0.8s! Игроки могут подключаться: localhost:25565`;
            showToast('Локальный сервер запущен ✓');
        } else {
            e.currentTarget.textContent = '▶ Запустить сервер';
            if (st) { st.textContent = 'Остановлен • localhost:25565'; st.style.color = '#94A3B8'; }
            if (log) log.textContent = '[Server] Сервер корректно сохранён и остановлен.';
        }
    });

    // TAB 6 & 7: Console & Settings
    $('btnClearConsole')?.addEventListener('click', () => {
        if (consoleOut) consoleOut.textContent = '[Console] Лог очищен.';
    });
    $('rngRamDemo')?.addEventListener('input', (e) => {
        if ($('lblRamVal')) $('lblRamVal').textContent = `${e.target.value} ГБ`;
    });
    $('btnCheckUpdDemo')?.addEventListener('click', () => {
        const b = $('llUpdBanner'), bt = $('llUpdBannerText');
        if (b && bt) {
            b.style.display = 'block';
            bt.textContent = '✓ У вас установлена актуальная версия DL Launcher v4.0.2 (SHA-256 проверен).';
        }
        showToast('Установлена последняя версия v4.0.2 ✓');
    });

    // Subtle 3D tilt + spotlight border on Bento & Download cards
    if (fine && !reduce) {
        document.querySelectorAll('.bento-card, .dl-card').forEach(card => {
            card.addEventListener('pointermove', (e) => {
                const r = card.getBoundingClientRect();
                card.style.setProperty('--mx', `${(e.clientX - r.left).toFixed(1)}px`);
                card.style.setProperty('--my', `${(e.clientY - r.top).toFixed(1)}px`);
            });
        });
    }

    // 5. Lightbox & Mobile drawer & Linux copy
    const lb = $('lightbox'), lbImg = $('lightboxImg');
    const closeLb = () => { if (lb) lb.hidden = true; document.body.style.overflow = ''; };
    document.querySelectorAll('[data-lightbox]').forEach(el => {
        el.addEventListener('click', () => {
            if (!lb || !lbImg) return;
            lbImg.src = el.dataset.lightbox;
            lb.hidden = false;
            document.body.style.overflow = 'hidden';
        });
    });
    $('lightboxClose')?.addEventListener('click', closeLb);
    lb?.addEventListener('click', (e) => { if (e.target === lb) closeLb(); });
    window.addEventListener('keydown', (e) => { if (e.key === 'Escape') closeLb(); });

    $('burgerBtn')?.addEventListener('click', () => { if ($('mobileMenu')) $('mobileMenu').hidden = !$('mobileMenu').hidden; });
    $('mobileMenu')?.querySelectorAll('a').forEach(a => a.addEventListener('click', () => { $('mobileMenu').hidden = true; }));
    $('copyLinuxCmd')?.addEventListener('click', async (e) => {
        try { await navigator.clipboard.writeText(e.currentTarget.dataset.cmd || ''); } catch { /* ignore */ }
        showToast('Команда скопирована ✓');
    });

    // 6. OS Auto-Detection & Live GitHub Releases
    const ua = (navigator.userAgent || '').toLowerCase();
    const os = ua.includes('mac') ? 'macos' : (ua.includes('linux') && !ua.includes('android') ? 'linux' : 'windows');
    document.querySelector(`.dl-card[data-os="${os}"]`)?.classList.add('is-recommended');
    const badgeEl = $({ windows: 'badgeWindows', macos: 'badgeMac', linux: 'badgeLinux' }[os]);
    if (badgeEl) badgeEl.hidden = false;

    const heroLabel = $('heroPrimaryLabel'), heroMeta = $('heroPrimaryMeta'), heroBtn = $('heroPrimaryBtn');
    if (os === 'macos' && heroLabel && heroMeta) { heroLabel.textContent = 'Скачать для macOS'; heroMeta.textContent = '.dmg'; }
    else if (os === 'linux' && heroLabel && heroMeta) { heroLabel.textContent = 'Скачать для Linux'; heroMeta.textContent = '.AppImage'; }

    const fmtMb = (b) => b > 0 ? `${(b / 1048576).toFixed(1)} МБ` : '';
    const bindAsset = (lId, sId, a, fb) => {
        const l = $(lId), s = $(sId);
        if (l && a) l.href = a.browser_download_url;
        if (s) s.textContent = a ? fmtMb(a.size) : fb;
    };

    (async () => {
        try {
            const resp = await fetch(API_URL, { headers: { Accept: 'application/vnd.github+json' } });
            if (!resp.ok) return;
            const rel = await resp.json();
            const tag = rel.tag_name || 'v4.0.2';
            const A = Array.isArray(rel.assets) ? rel.assets : [];
            const pick = (fn) => A.find(a => fn((a.name || '').toLowerCase()));
            const setup = pick(n => n.includes('setup') && n.endsWith('.exe'));
            const port = pick(n => !n.includes('setup') && n.endsWith('.exe'));
            const arm = pick(n => n.includes('arm64') && n.endsWith('.dmg'));
            const x64 = pick(n => n.includes('x64') && n.endsWith('.dmg'));
            const appImg = pick(n => n.endsWith('.appimage'));
            const deb = pick(n => n.endsWith('.deb')), rpm = pick(n => n.endsWith('.rpm'));

            if ($('releaseBadgeText')) $('releaseBadgeText').textContent = `${tag} · Windows · macOS · Linux`;
            if ($('releaseVersionLabel')) $('releaseVersionLabel').textContent = tag;
            bindAsset('dlWinSetup', 'sizeWinSetup', setup, 'Установщик');
            bindAsset('dlWinPortable', 'sizeWinPortable', port, 'Portable');
            bindAsset('dlMacArm', 'sizeMacArm', arm, '.dmg');
            bindAsset('dlMacX64', 'sizeMacX64', x64, '.dmg');
            bindAsset('dlLinuxAppImage', 'sizeLinuxAppImage', appImg, '.AppImage');
            if (deb && $('dlLinuxDeb')) { $('dlLinuxDeb').href = deb.browser_download_url; $('dlLinuxDeb').textContent = `.deb (${fmtMb(deb.size)})`; }
            if (rpm && $('dlLinuxRpm')) { $('dlLinuxRpm').href = rpm.browser_download_url; $('dlLinuxRpm').textContent = `.rpm (${fmtMb(rpm.size)})`; }
            const prim = os === 'macos' ? (arm || x64) : os === 'linux' ? (appImg || deb) : (setup || port);
            if (prim && heroBtn) { heroBtn.href = prim.browser_download_url; if (heroMeta) heroMeta.textContent = fmtMb(prim.size); }
        } catch { /* fallback URLs already wired */ }
    })();
})();