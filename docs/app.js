(() => {
    const REPO = 'dimaladno/DLLauncher';
    const API_URL = `https://api.github.com/repos/${REPO}/releases/latest`;
    const RELEASES_FALLBACK = `https://github.com/${REPO}/releases/latest`;
    const $ = (id) => document.getElementById(id);
    const root = document.documentElement;
    const body = document.body;
    const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const fine = matchMedia('(hover: hover) and (pointer: fine)').matches;

    // Static mode (?static) — used for screenshots / reduced-motion sharing
    if (location.search.includes('static')) {
        const st = document.createElement('style');
        st.textContent = '*,*::before,*::after{transition:none!important;animation-duration:.001ms!important}.preloader{display:none!important}.hero{min-height:860px!important}html{scroll-behavior:auto!important}';
        document.head.appendChild(st);
        body.classList.remove('is-loading'); body.classList.add('is-ready');
        document.querySelectorAll('[data-reveal]').forEach(el => el.classList.add('is-in'));
    }
    // 1. Preloader
    const fill = $('preloaderFill');
    requestAnimationFrame(() => { if (fill) fill.style.transform = 'scaleX(1)'; });
    function ready() {
        $('preloader')?.classList.add('is-done');
        body.classList.remove('is-loading');
        setTimeout(() => body.classList.add('is-ready'), 350);
    }
    window.addEventListener('load', () => setTimeout(ready, 700));
    setTimeout(ready, 3200);

    // 2. Scroll: progress, navbar, active link, hero parallax
    const nav = $('navbar'), prog = $('scrollProgress'), bg = $('heroParallaxBg');
    const gA = $('heroGlowAmber'), gE = $('heroGlowEmerald');
    function onScroll() {
        const y = window.scrollY, h = document.documentElement.scrollHeight - innerHeight;
        if (prog) prog.style.transform = `scaleX(${h > 0 ? y / h : 0})`;
        nav?.classList.toggle('is-scrolled', y > 40);
        if (!reduce && y < innerHeight * 1.2) {
            if (bg) bg.style.transform = `translate3d(0, ${y * 0.18}px, 0)`;
            if (gA) gA.style.transform = `translate3d(0, ${y * -0.12}px, 0)`;
            if (gE) gE.style.transform = `translate3d(0, ${y * 0.1}px, 0)`;
        }
    }
    addEventListener('scroll', onScroll, { passive: true });
    onScroll();

    const links = [...document.querySelectorAll('.nav-link[data-nav]')];
    const secs = links.map(l => document.getElementById(l.dataset.nav === 'top' ? 'heroSection' : l.dataset.nav));
    const spy = new IntersectionObserver((es) => es.forEach(e => {
        if (e.isIntersecting) {
            const i = secs.indexOf(e.target);
            links.forEach((l, j) => l.classList.toggle('is-active', i === j));
        }
    }), { rootMargin: '-45% 0px -50% 0px' });
    secs.forEach(s => s && spy.observe(s));

    // 3. Reveal on scroll
    const rev = new IntersectionObserver((es) => es.forEach(e => {
        if (e.isIntersecting) { e.target.classList.add('is-in'); rev.unobserve(e.target); }
    }), { threshold: 0.12 });
    document.querySelectorAll('[data-reveal]').forEach(el => rev.observe(el));

    // 4. Counters
    const cnt = new IntersectionObserver((es) => es.forEach(e => {
        if (!e.isIntersecting) return;
        const el = e.target, to = +el.dataset.count, t0 = performance.now();
        const step = (t) => {
            const k = Math.min(1, (t - t0) / 1400);
            el.textContent = Math.round(to * (1 - Math.pow(1 - k, 4)));
            if (k < 1) requestAnimationFrame(step);
        };
        requestAnimationFrame(step);
        cnt.unobserve(el);
    }), { threshold: 0.6 });
    document.querySelectorAll('[data-count]').forEach(el => cnt.observe(el));

    // 5. Custom cursor + magnetic
    if (fine && !reduce) {
        body.classList.add('has-cursor');
        const ring = $('cursorRing'), dot = $('cursorDot'), lab = $('cursorLabel');
        let mx = 0, my = 0, rx = 0, ry = 0;
        addEventListener('mousemove', (e) => {
            mx = e.clientX; my = e.clientY;
            dot.style.transform = `translate(${mx}px, ${my}px)`;
        });
        (function loop() {
            rx += (mx - rx) * 0.18; ry += (my - ry) * 0.18;
            ring.style.transform = `translate(${rx}px, ${ry}px)`;
            requestAnimationFrame(loop);
        })();
        document.querySelectorAll('a, button, [data-cursor]').forEach(el => {
            el.addEventListener('mouseenter', () => {
                const t = el.dataset.cursor;
                if (t) { lab.textContent = t; ring.classList.add('has-label'); }
                else ring.classList.add('is-hover');
            });
            el.addEventListener('mouseleave', () => ring.classList.remove('has-label', 'is-hover'));
        });
        document.querySelectorAll('[data-magnetic]').forEach(el => {
            el.addEventListener('mousemove', (e) => {
                const r = el.getBoundingClientRect();
                const x = (e.clientX - r.left - r.width / 2) * 0.22;
                const y = (e.clientY - r.top - r.height / 2) * 0.3;
                el.style.transform = `translate(${x}px, ${y}px)`;
            });
            el.addEventListener('mouseleave', () => { el.style.transform = ''; });
        });
    }

    // 6. Embers canvas
    const cv = $('emberCanvas');
    if (cv && !reduce) {
        const c = cv.getContext('2d');
        let W, H, parts = [];
        const size = () => { W = cv.width = cv.offsetWidth; H = cv.height = cv.offsetHeight; };
        size(); addEventListener('resize', size);
        const mk = () => ({ x: Math.random() * W, y: H + 10, r: Math.random() * 1.8 + 0.5, vy: Math.random() * 0.5 + 0.2, vx: (Math.random() - 0.5) * 0.3, a: Math.random() * 0.6 + 0.2, ph: Math.random() * 6 });
        for (let i = 0; i < 46; i++) { const p = mk(); p.y = Math.random() * H; parts.push(p); }
        (function draw() {
            c.clearRect(0, 0, W, H);
            parts.forEach((p, i) => {
                p.y -= p.vy; p.ph += 0.02; p.x += p.vx + Math.sin(p.ph) * 0.25;
                if (p.y < -10) parts[i] = mk();
                c.beginPath();
                c.fillStyle = `rgba(243,184,114,${p.a * (0.5 + 0.5 * Math.sin(p.ph * 2))})`;
                c.shadowBlur = 10; c.shadowColor = 'rgba(223,146,69,.9)';
                c.arc(p.x, p.y, p.r, 0, 6.283); c.fill();
            });
            requestAnimationFrame(draw);
        })();
    }

    // 7. Theatre: pills with curtain wipe + 3D tilt
    const img = $('showcaseImg'), curtain = $('theatreCurtain');
    const pills = [...document.querySelectorAll('#themePills .pill, #screenPills .pill')];
    pills.forEach(btn => btn.addEventListener('click', () => {
        if (btn.classList.contains('active')) return;
        pills.forEach(p => p.classList.remove('active'));
        btn.classList.add('active');
        root.style.setProperty('--stage-glow', btn.dataset.glow);
        root.style.setProperty('--stage-accent', btn.dataset.accent);
        curtain.classList.remove('run'); void curtain.offsetWidth; curtain.classList.add('run');
        setTimeout(() => {
            img.src = btn.dataset.img;
            $('showcaseTitle').textContent = btn.dataset.title;
            $('showcaseDesc').textContent = btn.dataset.desc;
        }, 380);
    }));
    const frame = $('theatreFrame');
    if (frame && fine && !reduce) {
        frame.addEventListener('mousemove', (e) => {
            const r = frame.getBoundingClientRect();
            const px = (e.clientX - r.left) / r.width - 0.5, py = (e.clientY - r.top) / r.height - 0.5;
            frame.style.transform = `rotateY(${px * 6}deg) rotateX(${-py * 5}deg)`;
        });
        frame.addEventListener('mouseleave', () => { frame.style.transform = ''; });
    }

    // 8. Lightbox
    const lb = $('lightbox'), lbImg = $('lightboxImg');
    const open = (s) => { lbImg.src = s; lb.hidden = false; body.style.overflow = 'hidden'; };
    const close = () => { lb.hidden = true; body.style.overflow = ''; };
    $('zoomBtn')?.addEventListener('click', () => open(img.src));
    img?.addEventListener('click', () => open(img.src));
    document.querySelectorAll('[data-lightbox]').forEach(el => el.addEventListener('click', () => open(el.dataset.lightbox)));
    $('lightboxClose')?.addEventListener('click', close);
    lb?.addEventListener('click', (e) => { if (e.target === lb) close(); });
    addEventListener('keydown', (e) => { if (e.key === 'Escape') close(); });

    // 9. Mobile menu
    const mb = $('mobileMenuBtn'), md = $('mobileDrawer');
    mb?.addEventListener('click', () => { md.hidden = !md.hidden; });
    md?.querySelectorAll('a').forEach(a => a.addEventListener('click', () => { md.hidden = true; }));

    // 10. Copy command
    const toast = $('toast');
    $('copyLinuxCmd')?.addEventListener('click', async (e) => {
        try { await navigator.clipboard.writeText(e.currentTarget.dataset.cmd); } catch {}
        toast.textContent = 'Команда скопирована ✓';
        toast.classList.add('show'); setTimeout(() => toast.classList.remove('show'), 2200);
    });

    // 11. OS detect
    const ua = (navigator.userAgent || '').toLowerCase();
    const os = ua.includes('mac') ? 'macos' : (ua.includes('linux') && !ua.includes('android') ? 'linux' : 'windows');
    document.querySelector(`.vault-card[data-os="${os}"]`)?.classList.add('is-recommended');
    const bd = $({ windows: 'badgeWindows', macos: 'badgeMac', linux: 'badgeLinux' }[os]); if (bd) bd.hidden = false;
    const heroBtn = $('heroPrimaryDownload'), heroLabel = $('heroPrimaryLabel'), heroMeta = $('heroPrimaryMeta');
    if (os === 'macos') { heroLabel.textContent = 'Скачать для macOS'; heroMeta.textContent = '.dmg'; }
    if (os === 'linux') { heroLabel.textContent = 'Скачать для Linux'; heroMeta.textContent = '.AppImage'; }

    // 12. Live release hydration (API with github.com redirect fallback)
    const mb2 = (b) => b ? `${(b / 1048576).toFixed(1)} МБ` : '';
    function bind(link, size, a, fb) {
        const l = $(link), s = $(size);
        if (l && a) l.href = a.browser_download_url;
        if (s) s.textContent = a ? mb2(a.size) : fb;
    }
    function setTag(tag) {
        const t = $('releasePillText'); if (t) t.textContent = `CREATIVE EDITION · ${tag.toUpperCase()} · WIN · MAC · LINUX`;
        const v = $('releaseVersionLabel'); if (v) v.textContent = tag;
        const s = $('releaseStripTitle'); if (s) s.textContent = `Актуальный релиз ${tag} · автообновление встроено в лаунчер`;
    }
    async function load() {
        try {
            const r = await fetch(API_URL, { headers: { Accept: 'application/vnd.github+json' } });
            if (!r.ok) throw new Error(r.status);
            const rel = await r.json();
            const A = rel.assets || [];
            const f = (fn) => A.find(a => fn((a.name || '').toLowerCase()));
            const setup = f(n => n.includes('setup') && n.endsWith('.exe'));
            const port = f(n => !n.includes('setup') && n.endsWith('.exe'));
            const arm = f(n => n.includes('arm64') && n.endsWith('.dmg'));
            const x64 = f(n => n.includes('x64') && n.endsWith('.dmg'));
            const app = f(n => n.endsWith('.appimage'));
            const deb = f(n => n.endsWith('.deb')), rpm = f(n => n.endsWith('.rpm'));
            setTag(rel.tag_name || 'v4.0.3');
            bind('dlWinSetup', 'sizeWinSetup', setup, 'Установщик');
            bind('dlWinPortable', 'sizeWinPortable', port, 'Portable');
            bind('dlMacArm', 'sizeMacArm', arm, '.dmg');
            bind('dlMacX64', 'sizeMacX64', x64, '.dmg');
            bind('dlLinuxAppImage', 'sizeLinuxAppImage', app, '.AppImage');
            if (deb) { $('dlLinuxDeb').href = deb.browser_download_url; $('dlLinuxDeb').textContent = `.deb (${mb2(deb.size)})`; }
            if (rpm) { $('dlLinuxRpm').href = rpm.browser_download_url; $('dlLinuxRpm').textContent = `.rpm (${mb2(rpm.size)})`; }
            const prim = os === 'macos' ? (arm || x64) : os === 'linux' ? (app || deb) : (setup || port);
            if (prim && heroBtn) { heroBtn.href = prim.browser_download_url; heroMeta.textContent = mb2(prim.size); }
            if (rel.published_at) $('releaseDateLabel').textContent = new Date(rel.published_at).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });
            const nb = $('releaseNotesBox');
            if (nb && rel.body && rel.body.trim()) { nb.textContent = rel.body.trim(); nb.hidden = false; }
        } catch {
            $('releaseStripTitle').textContent = 'Актуальные сборки всегда на GitHub Releases';
        }
    }
    load();
})();