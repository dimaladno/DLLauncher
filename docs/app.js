(() => {
    const REPO = 'dimaladno/DLLauncher';
    const API_URL = `https://api.github.com/repos/${REPO}/releases/latest`;
    const RELEASES_FALLBACK = `https://github.com/${REPO}/releases/latest`;
    const $ = (id) => document.getElementById(id);
    const root = document.documentElement;
    const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const fine = matchMedia('(hover: hover) and (pointer: fine)').matches;

    // 1. Scroll progress bar + navbar glass + subtle voxel parallax
    const nav = $('navbar');
    const prog = $('scrollProgress');
    const voxelBg = $('stageVoxel');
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

    // 2. Scrollspy for top navbar
    const navLinks = [...document.querySelectorAll('.nav-link[data-section]')];
    const sections = navLinks.map(l => document.getElementById(l.dataset.section));
    if ('IntersectionObserver' in window) {
        const spy = new IntersectionObserver((entries) => {
            entries.forEach(entry => {
                if (entry.isIntersecting) {
                    const idx = sections.indexOf(entry.target);
                    navLinks.forEach((l, i) => l.classList.toggle('is-active', i === idx));
                }
            });
        }, { rootMargin: '-40% 0px -50% 0px' });
        sections.forEach(s => s && spy.observe(s));

        const revealObs = new IntersectionObserver((entries) => {
            entries.forEach(entry => {
                if (entry.isIntersecting) {
                    entry.target.classList.add('is-visible');
                    revealObs.unobserve(entry.target);
                }
            });
        }, { threshold: 0.08, rootMargin: '0px 0px -40px 0px' });
        document.querySelectorAll('.reveal').forEach(el => revealObs.observe(el));
    } else {
        document.querySelectorAll('.reveal').forEach(el => el.classList.add('is-visible'));
    }

    if (location.search.includes('static')) {
        const st = document.createElement('style');
        st.textContent = '*{animation-duration:.001ms!important;transition-duration:.001ms!important}.hero-anim,.reveal{opacity:1!important;transform:none!important}html{scroll-behavior:auto!important}';
        document.head.appendChild(st);
        document.querySelectorAll('.hero-anim,.reveal').forEach(el => el.classList.add('is-visible'));
    }

    // 3. Crystalline particles canvas (matching launcher Midnight/Obsidian palette)
    const canvas = $('voxelCanvas');
    if (canvas && !reduce) {
        const ctx = canvas.getContext('2d');
        let w = 0, h = 0;
        const particles = [];
        const resize = () => {
            w = canvas.width = window.innerWidth;
            h = canvas.height = window.innerHeight;
        };
        resize();
        window.addEventListener('resize', resize, { passive: true });

        const palette = ['56,189,248', '129,140,248', '94,234,212'];
        const spawn = (randomY = false) => ({
            x: Math.random() * w,
            y: randomY ? Math.random() * h : h + 16,
            size: Math.random() * 2.2 + 0.9,
            vy: Math.random() * 0.42 + 0.14,
            vx: (Math.random() - 0.5) * 0.22,
            alpha: Math.random() * 0.48 + 0.16,
            phase: Math.random() * Math.PI * 2,
            rgb: palette[Math.floor(Math.random() * palette.length)]
        });
        for (let i = 0; i < 42; i++) particles.push(spawn(true));

        (function tick() {
            ctx.clearRect(0, 0, w, h);
            for (let i = 0; i < particles.length; i++) {
                const p = particles[i];
                p.y -= p.vy;
                p.phase += 0.018;
                p.x += p.vx + Math.sin(p.phase) * 0.18;
                if (p.y < -16) particles[i] = spawn(false);

                const a = p.alpha * (0.55 + 0.45 * Math.sin(p.phase * 1.6));
                ctx.fillStyle = `rgba(${p.rgb},${a.toFixed(3)})`;
                ctx.fillRect(p.x, p.y, p.size, p.size);
            }
            requestAnimationFrame(tick);
        })();
    }

        // 4. Live 3D Skin & Interactive Mini-Launcher Engine
    const skinEngine = window.DLSkin3D?.mount('skin3dCanvas');
    const liveLauncher = $('heroTiltFrame');
    const THEME_META = {
        midnight: 'Obsidian Prism', borealis: 'Borealis', crimson: 'Cyber Crimson',
        sakura: 'Sakura Noir', emerald: 'Emerald Void', gold: 'Obsidian Gold', amethyst: 'Amethyst Noir'
    };

    const heroDots = [...document.querySelectorAll('#heroQuickThemes .qt-dot')];
    heroDots.forEach(dot => dot.addEventListener('click', () => {
        const key = dot.dataset.theme;
        if (!key) return;
        heroDots.forEach(d => d.classList.remove('is-active'));
        dot.classList.add('is-active');
        const palette = skinEngine?.setTheme(key);
        if (palette && liveLauncher) {
            liveLauncher.style.setProperty('--ll-accent', palette.accent);
            liveLauncher.style.setProperty('--ll-accent2', palette.accent2);
            liveLauncher.style.setProperty('--ll-bg1', palette.bg1);
            liveLauncher.style.setProperty('--ll-bg2', palette.bg2);
            root.style.setProperty('--hero-glow', palette.glow);
        }
        if ($('llThemeBadge')) $('llThemeBadge').textContent = THEME_META[key] || key;
    }));

    $('btnSkinWalk')?.addEventListener('click', (e) => {
        const on = skinEngine?.toggleWalk();
        e.currentTarget.classList.toggle('is-on', !!on);
    });

    $('btnSkinSpin')?.addEventListener('click', (e) => {
        const on = skinEngine?.toggleSpin();
        e.currentTarget.classList.toggle('is-on', !!on);
    });

    const skinsOrder = [['shadow', 'Reaper'], ['prism', 'Prism'], ['crimson', 'Ronin']];
    let skinIdx = 0;
    $('btnSkinNext')?.addEventListener('click', () => {
        skinIdx = (skinIdx + 1) % skinsOrder.length;
        const [k, label] = skinsOrder[skinIdx];
        skinEngine?.setSkin(k);
        if ($('lblSkinName')) $('lblSkinName').textContent = label;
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
        const wrap = $('llProgressWrap');
        const fill = $('llProgressFill');
        const msg = $('llProgressMsg');
        const btnLbl = $('lblDemoPlay');
        if (wrap) wrap.hidden = false;
        if (btnLbl) btnLbl.textContent = 'ЗАПУСК…';

        const steps = [
            [24, 'Проверка Java 25…'],
            [56, 'Загрузка библиотек Fabric…'],
            [88, 'Инжект 3D-скина и плаща…'],
            [100, 'Minecraft запущен ✓']
        ];
        steps.forEach(([pct, text], idx) => {
            setTimeout(() => {
                if (fill) fill.style.width = `${pct}%`;
                if (msg) msg.textContent = text;
                if ($('llLaunchStatus') && pct === 100) $('llLaunchStatus').textContent = '● В игре';
                if (idx === steps.length - 1) {
                    setTimeout(() => {
                        demoLaunching = false;
                        if (wrap) wrap.hidden = true;
                        if (fill) fill.style.width = '0%';
                        if (btnLbl) btnLbl.textContent = '▶ ИГРАТЬ';
                        if ($('llLaunchStatus')) $('llLaunchStatus').textContent = '';
                    }, 1800);
                }
            }, idx * 480);
        });
    });

    // Cursor border spotlight on Bento & Download cards
    if (fine && !reduce) {
        document.querySelectorAll('.bento-card, .dl-card').forEach(card => {
            card.addEventListener('pointermove', (e) => {
                const r = card.getBoundingClientRect();
                card.style.setProperty('--mx', `${(e.clientX - r.left).toFixed(1)}px`);
                card.style.setProperty('--my', `${(e.clientY - r.top).toFixed(1)}px`);
            });
        });
    }

    function attachTilt(el, maxDeg = 4.5) {
        if (!el || !fine || reduce) return;
        el.addEventListener('mousemove', (e) => {
            const r = el.getBoundingClientRect();
            const px = (e.clientX - r.left) / r.width - 0.5;
            const py = (e.clientY - r.top) / r.height - 0.5;
            el.style.transform = `rotateY(${(px * maxDeg * 2).toFixed(2)}deg) rotateX(${(-py * maxDeg * 1.5).toFixed(2)}deg)`;
        });
        el.addEventListener('mouseleave', () => { el.style.transform = ''; });
    }
    attachTilt($('heroTiltFrame'), 1.8);
    attachTilt($('theatreCard'), 3.2);

    // 5. Showcase Interactive Pills (smooth fade/scale transition)
    const showImg = $('showcaseImg');
    const showTitle = $('showcaseTitle');
    const showDesc = $('showcaseDesc');
    const pills = [...document.querySelectorAll('#themePills .pill, #screenPills .pill')];
    pills.forEach(btn => btn.addEventListener('click', () => {
        if (btn.classList.contains('active')) return;
        pills.forEach(p => p.classList.remove('active'));
        btn.classList.add('active');
        root.style.setProperty('--stage-glow', btn.dataset.glow || 'rgba(56,189,248,0.28)');

        if (showImg) {
            showImg.classList.add('is-fading');
            const pre = new Image();
            const swap = () => {
                showImg.src = btn.dataset.img;
                if (showTitle) showTitle.textContent = btn.dataset.title || '';
                if (showDesc) showDesc.textContent = btn.dataset.desc || '';
                requestAnimationFrame(() => showImg.classList.remove('is-fading'));
            };
            pre.onload = () => setTimeout(swap, 120);
            pre.onerror = swap;
            pre.src = btn.dataset.img;
        }
    }));

    // 6. Fullscreen Lightbox
    const lb = $('lightbox');
    const lbImg = $('lightboxImg');
    const openLb = (src) => {
        if (!lb || !lbImg || !src) return;
        lbImg.src = src;
        lb.hidden = false;
        document.body.style.overflow = 'hidden';
    };
    const closeLb = () => {
        if (!lb) return;
        lb.hidden = true;
        document.body.style.overflow = '';
    };
    heroImg?.addEventListener('click', () => openLb(heroImg.src));
    $('heroExpandBtn')?.addEventListener('click', () => openLb(heroImg?.src));
    showImg?.addEventListener('click', () => openLb(showImg.src));
    $('showcaseZoomBtn')?.addEventListener('click', () => openLb(showImg?.src));
    document.querySelectorAll('[data-lightbox]').forEach(el => {
        el.addEventListener('click', () => openLb(el.dataset.lightbox));
    });
    $('lightboxClose')?.addEventListener('click', closeLb);
    lb?.addEventListener('click', (e) => { if (e.target === lb) closeLb(); });
    window.addEventListener('keydown', (e) => { if (e.key === 'Escape') closeLb(); });

    // 7. Mobile menu + Linux command copy
    const burger = $('burgerBtn');
    const mobileMenu = $('mobileMenu');
    burger?.addEventListener('click', () => {
        if (!mobileMenu) return;
        mobileMenu.hidden = !mobileMenu.hidden;
    });
    mobileMenu?.querySelectorAll('a').forEach(a => a.addEventListener('click', () => { mobileMenu.hidden = true; }));

    const toast = $('toast');
    $('copyLinuxCmd')?.addEventListener('click', async (e) => {
        try { await navigator.clipboard.writeText(e.currentTarget.dataset.cmd || ''); } catch { /* ignore */ }
        if (toast) {
            toast.textContent = 'Команда скопирована ✓';
            toast.classList.add('show');
            setTimeout(() => toast.classList.remove('show'), 2200);
        }
    });

    // 8. OS Auto-Detection & GitHub Releases Hydration
    const ua = (navigator.userAgent || '').toLowerCase();
    const os = ua.includes('mac') ? 'macos' : (ua.includes('linux') && !ua.includes('android') ? 'linux' : 'windows');
    document.querySelector(`.dl-card[data-os="${os}"]`)?.classList.add('is-recommended');
    const badgeMap = { windows: 'badgeWindows', macos: 'badgeMac', linux: 'badgeLinux' };
    const badgeEl = $(badgeMap[os]);
    if (badgeEl) badgeEl.hidden = false;

    const heroLabel = $('heroPrimaryLabel');
    const heroMeta = $('heroPrimaryMeta');
    const heroBtn = $('heroPrimaryBtn');
    if (os === 'macos' && heroLabel && heroMeta) {
        heroLabel.textContent = 'Скачать для macOS';
        heroMeta.textContent = '.dmg';
    } else if (os === 'linux' && heroLabel && heroMeta) {
        heroLabel.textContent = 'Скачать для Linux';
        heroMeta.textContent = '.AppImage';
    }

    const fmtMb = (bytes) => bytes > 0 ? `${(bytes / 1048576).toFixed(1)} МБ` : '';
    function bindAsset(linkId, sizeId, asset, fallback) {
        const a = $(linkId), s = $(sizeId);
        if (a && asset) a.href = asset.browser_download_url;
        if (s) s.textContent = asset ? fmtMb(asset.size) : fallback;
    }

    async function loadLatestRelease() {
        try {
            const resp = await fetch(API_URL, { headers: { Accept: 'application/vnd.github+json' } });
            if (!resp.ok) throw new Error(String(resp.status));
            const rel = await resp.json();
            const tag = rel.tag_name || 'v4.0.2';
            const assets = Array.isArray(rel.assets) ? rel.assets : [];
            const pick = (fn) => assets.find(a => fn((a.name || '').toLowerCase()));

            const setup = pick(n => n.includes('setup') && n.endsWith('.exe'));
            const port = pick(n => !n.includes('setup') && n.endsWith('.exe'));
            const arm = pick(n => n.includes('arm64') && n.endsWith('.dmg'));
            const x64 = pick(n => n.includes('x64') && n.endsWith('.dmg'));
            const appImg = pick(n => n.endsWith('.appimage'));
            const deb = pick(n => n.endsWith('.deb'));
            const rpm = pick(n => n.endsWith('.rpm'));
            const sums = pick(n => n === 'sha256sums.txt');

            if ($('releaseBadgeText')) $('releaseBadgeText').textContent = `${tag} · Windows · macOS · Linux`;
            if ($('releaseVersionLabel')) $('releaseVersionLabel').textContent = tag;
            if ($('releaseStripTitle')) $('releaseStripTitle').textContent = `Актуальный релиз ${tag} · автообновление встроено в лаунчер`;
            if ($('releaseNotesLink') && rel.html_url) $('releaseNotesLink').href = rel.html_url;
            if ($('shaLink') && sums) $('shaLink').href = sums.browser_download_url;

            if (rel.published_at && $('releaseDateLabel')) {
                $('releaseDateLabel').textContent = new Date(rel.published_at).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });
            }

            bindAsset('dlWinSetup', 'sizeWinSetup', setup, 'Установщик');
            bindAsset('dlWinPortable', 'sizeWinPortable', port, 'Portable');
            bindAsset('dlMacArm', 'sizeMacArm', arm, '.dmg');
            bindAsset('dlMacX64', 'sizeMacX64', x64, '.dmg');
            bindAsset('dlLinuxAppImage', 'sizeLinuxAppImage', appImg, '.AppImage');

            if (deb && $('dlLinuxDeb')) {
                $('dlLinuxDeb').href = deb.browser_download_url;
                $('dlLinuxDeb').textContent = `.deb (${fmtMb(deb.size)})`;
            }
            if (rpm && $('dlLinuxRpm')) {
                $('dlLinuxRpm').href = rpm.browser_download_url;
                $('dlLinuxRpm').textContent = `.rpm (${fmtMb(rpm.size)})`;
            }

            const primary = os === 'macos' ? (arm || x64) : os === 'linux' ? (appImg || deb) : (setup || port);
            if (primary && heroBtn) {
                heroBtn.href = primary.browser_download_url;
                if (heroMeta) heroMeta.textContent = fmtMb(primary.size);
            }
        } catch {
            if ($('releaseNotesLink')) $('releaseNotesLink').href = RELEASES_FALLBACK;
        }
    }
    loadLatestRelease();
})();