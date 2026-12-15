(() => {
    const REPO = 'dimaladno/DLLauncher';
    const RELEASES_API_URL = `https://api.github.com/repos/${REPO}/releases?per_page=8`;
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

    // 4. Static Real Launcher Theme Screenshot Switcher (zero 3D canvas / zero motion)
    const STATIC_THEMES = {
        midnight:   { name: 'Obsidian Prism',   src: 'assets/theme-midnight.jpg',   glow: 'rgba(56, 189, 248, 0.28)' },
        aurora:     { name: 'Borealis',         src: 'assets/theme-aurora.jpg',     glow: 'rgba(45, 212, 191, 0.28)' },
        cybernight: { name: 'Cyber Crimson',    src: 'assets/theme-cybernight.jpg', glow: 'rgba(244, 63, 94, 0.28)' },
        sakura:     { name: 'Sakura Noir',      src: 'assets/theme-sakura.jpg',     glow: 'rgba(236, 72, 153, 0.28)' },
        forest:     { name: 'Emerald Void',     src: 'assets/theme-forest.jpg',     glow: 'rgba(52, 211, 153, 0.28)' },
        golden:     { name: 'Obsidian Gold',    src: 'assets/theme-golden.jpg',     glow: 'rgba(245, 158, 11, 0.28)' },
        light:      { name: 'Alabaster Studio', src: 'assets/theme-light.jpg',      glow: 'rgba(148, 163, 184, 0.26)' }
    };

    const heroImg = $('heroShowcaseImg');
    const heroThemeCaption = $('heroThemeCaption');
    function selectStaticTheme(key) {
        if (!Object.hasOwn(STATIC_THEMES, key)) return;
        const th = STATIC_THEMES[key];
        if (!th || !heroImg) return;
        heroImg.src = th.src;
        heroImg.dataset.lightbox = th.src;
        heroImg.alt = `Главный экран DL Launcher — ${th.name}`;
        if (heroThemeCaption) heroThemeCaption.textContent = `Тема: ${th.name}`;
        root.style.setProperty('--hero-glow', th.glow);
        document.querySelectorAll('#heroQuickThemes .qt-dot').forEach(d => d.classList.toggle('is-active', d.dataset.theme === key));
    }

    document.querySelectorAll('#heroQuickThemes .qt-dot').forEach(dot => {
        dot.addEventListener('click', () => selectStaticTheme(dot.dataset.theme));
    });

    $('heroExpandBtn')?.addEventListener('click', () => {
        heroImg?.click();
    });

    // Subtle spotlight border on Bento & Download cards
    if (fine && !reduce) {
        document.querySelectorAll('.bento-card, .dl-card').forEach(card => {
            card.addEventListener('pointermove', (e) => {
                const r = card.getBoundingClientRect();
                card.style.setProperty('--mx', `${(e.clientX - r.left).toFixed(1)}px`);
                card.style.setProperty('--my', `${(e.clientY - r.top).toFixed(1)}px`);
            });
        });
    }

    // 5. Lightbox, Mobile drawer (with aria-expanded), Linux copy & FAQ search/filter
    const lb = $('lightbox'), lbImg = $('lightboxImg');
    const closeLb = () => { if (lb) lb.hidden = true; if (lbImg) lbImg.removeAttribute('src'); document.body.style.overflow = ''; };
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

    const burger = $('burgerBtn'), mobileMenu = $('mobileMenu');
    const setMobileOpen = (open) => {
        if (!mobileMenu || !burger) return;
        mobileMenu.hidden = !open;
        burger.setAttribute('aria-expanded', open ? 'true' : 'false');
    };
    burger?.addEventListener('click', () => setMobileOpen(mobileMenu ? mobileMenu.hidden : false));
    mobileMenu?.querySelectorAll('a').forEach(a => a.addEventListener('click', () => setMobileOpen(false)));
    window.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') { closeLb(); setMobileOpen(false); }
    });

    $('copyLinuxCmd')?.addEventListener('click', async (e) => {
        try { await navigator.clipboard.writeText(e.currentTarget.dataset.cmd || ''); } catch { /* ignore */ }
        showToast('Команда скопирована ✓');
    });

    // Interactive FAQ Search & Category Filter
    const faqInput = $('faqSearch');
    const faqItems = [...document.querySelectorAll('#faqList .faq-item')];
    const faqEmpty = $('faqEmpty');
    let activeFaqCat = 'all';

    function filterFaq() {
        const q = (faqInput?.value || '').trim().toLowerCase();
        let shown = 0;
        faqItems.forEach(item => {
            const catOk = activeFaqCat === 'all' || item.dataset.cat === activeFaqCat;
            const textOk = !q || (item.textContent || '').toLowerCase().includes(q);
            const visible = catOk && textOk;
            item.hidden = !visible;
            if (visible) shown++;
        });
        if (faqEmpty) faqEmpty.hidden = shown > 0;
    }

    faqInput?.addEventListener('input', filterFaq);
    document.querySelectorAll('[data-faq-cat]').forEach(btn => {
        btn.addEventListener('click', () => {
            activeFaqCat = btn.dataset.faqCat || 'all';
            document.querySelectorAll('[data-faq-cat]').forEach(b => b.classList.toggle('is-active', b === btn));
            filterFaq();
        });
    });

    // 6. OS Auto-Detection + Real GitHub Releases Download Center & Changelog
    const ua = (navigator.userAgent || '').toLowerCase();
    const os = ua.includes('mac') ? 'macos' : (ua.includes('linux') && !ua.includes('android') ? 'linux' : 'windows');
    document.querySelector(`.dl-card[data-os="${os}"]`)?.classList.add('is-recommended');
    const badgeEl = $({ windows: 'badgeWindows', macos: 'badgeMac', linux: 'badgeLinux' }[os]);
    if (badgeEl) badgeEl.hidden = false;

    const heroLabel = $('heroPrimaryLabel'), heroMeta = $('heroPrimaryMeta'), heroBtn = $('heroPrimaryBtn');
    if (os === 'macos' && heroLabel && heroMeta) { heroLabel.textContent = 'Скачать для macOS'; heroMeta.textContent = '.dmg'; }
    else if (os === 'linux' && heroLabel && heroMeta) { heroLabel.textContent = 'Скачать для Linux'; heroMeta.textContent = '.AppImage'; }

    const fmtMb = (b) => { if (!(b > 0)) return ''; if (b < 1024) return `${b} Б`; if (b < 1048576) return `${(b / 1024).toFixed(1)} КБ`; return `${(b / 1048576).toFixed(1)} МБ`; };
    const fmtDate = (iso) => {
        if (!iso) return '';
        try {
            return new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(iso));
        } catch { return iso.slice(0, 10); }
    };
    const ALLOWED_RELEASE_HOSTS = new Set([
        'github.com',
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com',
        'github-releases.githubusercontent.com',
        'codeload.github.com'
    ]);
    const isSafeHttpsUrl = (u) => {
        if (typeof u !== 'string' || u.length > 512) return false;
        try {
            const parsed = new URL(u);
            if (parsed.protocol !== 'https:' || parsed.username || parsed.password) return false;
            const host = parsed.hostname.toLowerCase();
            if (!ALLOWED_RELEASE_HOSTS.has(host)) return false;
            if (host === 'github.com' && !parsed.pathname.toLowerCase().startsWith(`/${REPO.toLowerCase()}/`)) return false;
            return true;
        } catch {
            return false;
        }
    };
    const bindAsset = (lId, sId, a, fb) => {
        const l = $(lId), s = $(sId);
        if (l && a && isSafeHttpsUrl(a.browser_download_url)) l.href = a.browser_download_url;
        if (s) s.textContent = a ? fmtMb(a.size) : fb;
    };

    // Safe Markdown-to-DOM renderer for GitHub Release Notes (strictly zero innerHTML!)
    function renderSafeReleaseNotes(container, bodyText) {
        container.textContent = '';
        const lines = (bodyText || '').slice(0, 12000).split(/\r?\n/);
        let listEl = null;
        let renderedCount = 0;

        const cleanInline = (s) => s.replace(/\*\*(.*?)\*\*/g, '$1').replace(/`([^`]+)`/g, '$1').trim();

        lines.forEach(raw => {
            const line = raw.trim();
            if (!line || line === '---') { listEl = null; return; }
            if (line.startsWith('### ') || line.startsWith('## ')) {
                listEl = null;
                const h = document.createElement('h4');
                h.textContent = cleanInline(line.replace(/^#{2,3}\s+/, ''));
                container.appendChild(h);
                renderedCount++;
            } else if (line.startsWith('- ') || line.startsWith('* ')) {
                if (!listEl) {
                    listEl = document.createElement('ul');
                    container.appendChild(listEl);
                }
                const li = document.createElement('li');
                li.textContent = cleanInline(line.slice(2));
                listEl.appendChild(li);
                renderedCount++;
            } else {
                listEl = null;
                const p = document.createElement('p');
                p.textContent = cleanInline(line);
                container.appendChild(p);
                renderedCount++;
            }
        });

        if (renderedCount === 0) {
            const p = document.createElement('p');
            p.textContent = 'Подробное описание изменений доступно на странице релиза GitHub.';
            container.appendChild(p);
        }
    }

    function renderChangelogRelease(rel) {
        if (!rel) return;
        const tag = rel.tag_name || 'Release';
        if ($('clTitle')) $('clTitle').textContent = rel.name || `DL Launcher ${tag}`;
        if ($('clMeta')) {
            const dt = fmtDate(rel.published_at);
            const assetCount = Array.isArray(rel.assets) ? rel.assets.length : 0;
            $('clMeta').textContent = dt ? `${tag} · Опубликован ${dt} · Файлов: ${assetCount}` : `${tag} · Файлов: ${assetCount}`;
        }
        if ($('clReleaseLink') && isSafeHttpsUrl(rel.html_url)) $('clReleaseLink').href = rel.html_url;
        if ($('clBody')) renderSafeReleaseNotes($('clBody'), rel.body || '');

        const assetsBox = $('clAssets');
        if (assetsBox) {
            assetsBox.textContent = '';
            const assets = Array.isArray(rel.assets) ? rel.assets : [];
            if (assets.length > 0) {
                assetsBox.hidden = false;
                assets.forEach(a => {
                    if (!isSafeHttpsUrl(a.browser_download_url)) return;
                    const chip = document.createElement('a');
                    chip.className = 'cl-asset-chip';
                    chip.href = a.browser_download_url;
                    chip.rel = 'noopener noreferrer';
                    const nameSpan = document.createElement('span');
                    nameSpan.textContent = a.name;
                    const sizeSmall = document.createElement('small');
                    sizeSmall.textContent = fmtMb(a.size);
                    chip.append(nameSpan, sizeSmall);
                    assetsBox.appendChild(chip);
                });
            } else {
                assetsBox.hidden = true;
            }
        }
    }

    function showApiFallback(reason) {
        if ($('releaseVersionLabel')) $('releaseVersionLabel').textContent = 'GitHub Releases';
        if ($('apiNotice')) {
            $('apiNotice').textContent = `${reason} Вы можете безопасно скачать актуальную версию напрямую через проверенные ссылки ниже или на странице GitHub Releases.`;
            $('apiNotice').hidden = false;
        }
        if ($('clTitle')) $('clTitle').textContent = 'История обновлений на GitHub Releases';
        if ($('clMeta')) $('clMeta').textContent = 'GitHub API временно недоступен — откройте страницу релизов или CHANGELOG.md';
        if ($('clBody')) {
            $('clBody').textContent = '';
            const p = document.createElement('p');
            p.textContent = 'Не удалось загрузить ленту релизов автоматически (возможно ограничение сети или лимит GitHub API). Полный список версий, контрольные суммы SHA256SUMS.txt и архивы исходного кода доступны по кнопкам выше.';
            $('clBody').appendChild(p);
        }
    }

    (async () => {
        try {
            const ac = typeof AbortController === 'function' ? new AbortController() : null;
            const timer = ac ? setTimeout(() => ac.abort(), 8000) : null;
            const resp = await fetch(RELEASES_API_URL, {
                headers: { Accept: 'application/vnd.github+json' },
                referrerPolicy: 'no-referrer',
                signal: ac?.signal
            }).finally(() => { if (timer) clearTimeout(timer); });
            if (!resp.ok) {
                showApiFallback(`GitHub Releases API вернул статус ${resp.status}.`);
                return;
            }
            const list = await resp.json();
            const releases = Array.isArray(list) ? list.filter(r => r && !r.draft) : [];
            if (releases.length === 0) {
                showApiFallback('Опубликованные релизы пока не найдены.');
                return;
            }

            const rel = releases.find(r => !r.prerelease) || releases[0];
            const tag = rel.tag_name || 'latest';
            const publishedDate = fmtDate(rel.published_at);
            const A = Array.isArray(rel.assets) ? rel.assets : [];
            const pick = (fn) => A.find(a => fn((a.name || '').toLowerCase()));
            const setup = pick(n => n.includes('setup') && n.endsWith('.exe'));
            const port = pick(n => !n.includes('setup') && n.endsWith('.exe'));
            const arm = pick(n => n.includes('arm64') && n.endsWith('.dmg'));
            const x64 = pick(n => n.includes('x64') && n.endsWith('.dmg'));
            const appImg = pick(n => n.endsWith('.appimage'));
            const deb = pick(n => n.endsWith('.deb')), rpm = pick(n => n.endsWith('.rpm'));
            const sha = pick(n => n.includes('sha256'));

            if ($('releaseBadgeText')) $('releaseBadgeText').textContent = `${tag} · Windows · macOS · Linux`;
            if ($('heroReleaseBadge') && isSafeHttpsUrl(rel.html_url)) $('heroReleaseBadge').href = rel.html_url;
            if ($('releaseVersionLabel')) $('releaseVersionLabel').textContent = tag;
            if ($('releaseDateLabel') && publishedDate) $('releaseDateLabel').textContent = `· опубликован ${publishedDate}`;

            bindAsset('dlWinSetup', 'sizeWinSetup', setup, 'Установщик');
            bindAsset('dlWinPortable', 'sizeWinPortable', port, 'Portable');
            bindAsset('dlMacArm', 'sizeMacArm', arm, '.dmg');
            bindAsset('dlMacX64', 'sizeMacX64', x64, '.dmg');
            bindAsset('dlLinuxAppImage', 'sizeLinuxAppImage', appImg, '.AppImage');
            if (deb && $('dlLinuxDeb') && isSafeHttpsUrl(deb.browser_download_url)) {
                $('dlLinuxDeb').href = deb.browser_download_url;
                $('dlLinuxDeb').textContent = `.deb (${fmtMb(deb.size)})`;
            }
            if (rpm && $('dlLinuxRpm') && isSafeHttpsUrl(rpm.browser_download_url)) {
                $('dlLinuxRpm').href = rpm.browser_download_url;
                $('dlLinuxRpm').textContent = `.rpm (${fmtMb(rpm.size)})`;
            }
            if (sha && $('linkSha256') && isSafeHttpsUrl(sha.browser_download_url)) {
                $('linkSha256').href = sha.browser_download_url;
            }
            if ($('rsTitle')) $('rsTitle').textContent = `Релиз ${tag}${publishedDate ? ' от ' + publishedDate : ''} · ECDSA / SHA-256`;
            const prim = os === 'macos' ? (arm || x64) : os === 'linux' ? (appImg || deb) : (setup || port);
            if (prim && heroBtn && isSafeHttpsUrl(prim.browser_download_url)) {
                heroBtn.href = prim.browser_download_url;
                if (heroMeta) heroMeta.textContent = fmtMb(prim.size);
            }

            // Build Changelog version switcher tabs
            const tabsBox = $('clTabs');
            if (tabsBox) {
                tabsBox.textContent = '';
                releases.slice(0, 6).forEach((r, idx) => {
                    const btn = document.createElement('button');
                    btn.type = 'button';
                    btn.role = 'tab';
                    btn.className = 'cl-tab' + (idx === 0 ? ' is-active' : '');
                    btn.setAttribute('aria-selected', idx === 0 ? 'true' : 'false');
                    btn.textContent = r.tag_name || `#${idx + 1}`;
                    btn.addEventListener('click', () => {
                        tabsBox.querySelectorAll('.cl-tab').forEach(b => {
                            b.classList.toggle('is-active', b === btn);
                            b.setAttribute('aria-selected', b === btn ? 'true' : 'false');
                        });
                        renderChangelogRelease(r);
                    });
                    tabsBox.appendChild(btn);
                });
            }
            renderChangelogRelease(releases[0]);
        } catch {
            showApiFallback('Не удалось связаться с GitHub Releases API.');
        }
    })();
})();