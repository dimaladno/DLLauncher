(() => {
    const REPO = 'dimaladno/DLLauncher';
    const API_URL = `https://api.github.com/repos/${REPO}/releases/latest`;
    const RELEASES_FALLBACK = `https://github.com/${REPO}/releases/latest`;

    const root = document.documentElement;
    const showcaseImg = document.getElementById('showcaseImg');
    const allPills = Array.from(document.querySelectorAll('#themePills .pill, #screenPills .pill'));

    // 1. Interactive Theme & Screen Switcher
    function activatePill(btn) {
        allPills.forEach(p => p.classList.remove('active'));
        btn.classList.add('active');
        const nextSrc = btn.dataset.img;
        const glow = btn.dataset.glow || 'rgba(59,130,246,0.22)';
        const accent = btn.dataset.accent || '#3B82F6';
        root.style.setProperty('--glow', glow);
        root.style.setProperty('--accent', accent);

        if (showcaseImg && nextSrc && showcaseImg.getAttribute('src') !== nextSrc) {
            showcaseImg.classList.add('is-fading');
            const preload = new Image();
            preload.onload = () => {
                showcaseImg.src = nextSrc;
                requestAnimationFrame(() => showcaseImg.classList.remove('is-fading'));
            };
            preload.onerror = () => {
                showcaseImg.src = nextSrc;
                showcaseImg.classList.remove('is-fading');
            };
            preload.src = nextSrc;
        }
    }

    allPills.forEach(btn => btn.addEventListener('click', () => activatePill(btn)));

    // 2. Fullscreen Lightbox
    const lightbox = document.getElementById('lightbox');
    const lightboxImg = document.getElementById('lightboxImg');
    const lightboxClose = document.getElementById('lightboxClose');
    const zoomBtn = document.getElementById('zoomBtn');

    function openLightbox(src) {
        if (!lightbox || !lightboxImg) return;
        lightboxImg.src = src;
        lightbox.hidden = false;
        document.body.style.overflow = 'hidden';
    }
    function closeLightbox() {
        if (!lightbox) return;
        lightbox.hidden = true;
        document.body.style.overflow = '';
    }

    zoomBtn?.addEventListener('click', () => openLightbox(showcaseImg.src));
    showcaseImg?.addEventListener('click', () => openLightbox(showcaseImg.src));
    document.querySelectorAll('[data-lightbox]').forEach(el => {
        el.addEventListener('click', () => openLightbox(el.getAttribute('data-lightbox')));
    });
    lightboxClose?.addEventListener('click', closeLightbox);
    lightbox?.addEventListener('click', e => { if (e.target === lightbox) closeLightbox(); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') closeLightbox(); });

    // 3. OS Detection for Smart Primary Download Button
    function detectOs() {
        const ua = (navigator.userAgent || '').toLowerCase();
        const plat = (navigator.platform || '').toLowerCase();
        if (ua.includes('mac') || plat.includes('mac')) return 'macos';
        if (ua.includes('linux') && !ua.includes('android')) return 'linux';
        return 'windows';
    }

    const userOs = detectOs();
    const osBadgeMap = { windows: 'badgeWindows', macos: 'badgeMac', linux: 'badgeLinux' };
    const recCard = document.querySelector(`.dl-card[data-os="${userOs}"]`);
    if (recCard) recCard.classList.add('is-recommended');
    const recBadge = document.getElementById(osBadgeMap[userOs]);
    if (recBadge) recBadge.hidden = false;

    const heroBtn = document.getElementById('heroPrimaryDownload');
    const heroLabel = document.getElementById('heroPrimaryLabel');
    const heroMeta = document.getElementById('heroPrimaryMeta');

    if (userOs === 'macos') {
        heroLabel.textContent = 'Скачать для macOS';
        heroMeta.textContent = '.dmg';
    } else if (userOs === 'linux') {
        heroLabel.textContent = 'Скачать для Linux';
        heroMeta.textContent = '.AppImage';
    }

    function fmtMb(bytes) {
        if (!bytes || bytes <= 0) return '';
        return `${(bytes / (1024 * 1024)).toFixed(1)} МБ`;
    }

    function bindAsset(linkId, sizeId, asset, fallbackSize) {
        const a = document.getElementById(linkId);
        const s = document.getElementById(sizeId);
        if (a) a.href = asset ? asset.browser_download_url : RELEASES_FALLBACK;
        if (s) s.textContent = asset ? fmtMb(asset.size) : fallbackSize;
    }

    // 4. Live GitHub Releases API Hydrator
    async function loadLatestRelease() {
        try {
            const resp = await fetch(API_URL, { headers: { Accept: 'application/vnd.github+json' } });
            if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
            const rel = await resp.json();
            const tag = rel.tag_name || 'v4.0.0';
            const assets = Array.isArray(rel.assets) ? rel.assets : [];

            const byName = (pred) => assets.find(a => pred((a.name || '').toLowerCase()));
            const winSetup = byName(n => n.includes('setup') && n.endsWith('.exe'));
            const winPort = byName(n => !n.includes('setup') && n.endsWith('.exe'));
            const macArm = byName(n => n.includes('arm64') && n.endsWith('.dmg'));
            const macX64 = byName(n => n.includes('x64') && n.endsWith('.dmg'));
            const linApp = byName(n => n.endsWith('.appimage'));
            const linDeb = byName(n => n.endsWith('.deb'));
            const linRpm = byName(n => n.endsWith('.rpm'));
            const shaFile = byName(n => n === 'sha256sums.txt');

            const pillText = document.getElementById('releasePillText');
            if (pillText) pillText.textContent = `${tag} · Windows · macOS · Linux`;

            const verLbl = document.getElementById('releaseVersionLabel');
            if (verLbl) verLbl.textContent = tag;

            const dateLbl = document.getElementById('releaseDateLabel');
            if (dateLbl && rel.published_at) {
                const d = new Date(rel.published_at);
                dateLbl.textContent = d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });
            }

            bindAsset('dlWinSetup', 'sizeWinSetup', winSetup, 'Установщик');
            bindAsset('dlWinPortable', 'sizeWinPortable', winPort, 'Portable');
            bindAsset('dlMacArm', 'sizeMacArm', macArm, '.dmg');
            bindAsset('dlMacX64', 'sizeMacX64', macX64, '.dmg');
            bindAsset('dlLinuxAppImage', 'sizeLinuxAppImage', linApp, '.AppImage');

            const debEl = document.getElementById('dlLinuxDeb');
            if (debEl && linDeb) { debEl.href = linDeb.browser_download_url; debEl.textContent = `.deb (${fmtMb(linDeb.size)})`; }
            const rpmEl = document.getElementById('dlLinuxRpm');
            if (rpmEl && linRpm) { rpmEl.href = linRpm.browser_download_url; rpmEl.textContent = `.rpm (${fmtMb(linRpm.size)})`; }

            const shaEl = document.getElementById('shaLink');
            if (shaEl && shaFile) shaEl.href = shaFile.browser_download_url;

            // Wire hero primary CTA directly to best asset for detected OS
            let primaryAsset = winSetup || winPort;
            if (userOs === 'macos') primaryAsset = macArm || macX64;
            else if (userOs === 'linux') primaryAsset = linApp || linDeb;

            if (heroBtn && primaryAsset) {
                heroBtn.href = primaryAsset.browser_download_url;
                if (heroMeta) heroMeta.textContent = fmtMb(primaryAsset.size);
            }

            const stripTitle = document.getElementById('releaseStripTitle');
            if (stripTitle) stripTitle.textContent = `Актуальный релиз ${tag} · автообновление активно в лаунчере`;

            const notesBox = document.getElementById('releaseNotesBox');
            if (notesBox && rel.body && rel.body.trim()) {
                notesBox.textContent = rel.body.trim();
                notesBox.hidden = false;
            }
        } catch {
            const stripTitle = document.getElementById('releaseStripTitle');
            if (stripTitle) stripTitle.textContent = 'Актуальные сборки всегда доступны на GitHub Releases';
        }
    }

    loadLatestRelease();
})();