(() => {
  const REPO = 'dimaladno/DLLauncher';
  const THEMES = [
    { id: 'aurora',     name: 'Aurora',      img: './assets/theme-aurora.jpg' },
    { id: 'sakura',     name: 'Sakura',      img: './assets/theme-sakura.jpg' },
    { id: 'forest',     name: 'Forest',      img: './assets/theme-forest.jpg' },
    { id: 'cybernight', name: 'Cyber Night', img: './assets/theme-cybernight.jpg' },
    { id: 'ocean',      name: 'Ocean',       img: './assets/theme-ocean.jpg' },
    { id: 'midnight',   name: 'Midnight',    img: './assets/theme-midnight.jpg' },
    { id: 'light',      name: 'Light',       img: './assets/theme-light.jpg' }
  ];

  const htmlEl = document.documentElement;
  const heroImg = document.getElementById('heroShowcaseImg');
  const cycleBtn = document.getElementById('themeCycleBtn');
  const cycleLabel = document.getElementById('themeCycleLabel');
  const pills = Array.from(document.querySelectorAll('[data-theme-pick]'));

  let activeTheme = localStorage.getItem('dl_web_theme') || 'aurora';
  if (!THEMES.some(t => t.id === activeTheme)) activeTheme = 'aurora';

  function applyTheme(id, animateImg = true) {
    const def = THEMES.find(t => t.id === id) || THEMES[0];
    activeTheme = def.id;
    htmlEl.setAttribute('data-theme', def.id);
    localStorage.setItem('dl_web_theme', def.id);
    if (cycleLabel) cycleLabel.textContent = def.name;

    pills.forEach(btn => {
      const isMatch = btn.dataset.themePick === def.id;
      btn.classList.toggle('active', isMatch);
      btn.setAttribute('aria-selected', String(isMatch));
    });

    if (heroImg && heroImg.getAttribute('src') !== def.img) {
      if (animateImg) {
        heroImg.classList.add('fading');
        setTimeout(() => {
          heroImg.src = def.img;
          heroImg.alt = `Интерфейс DL Launcher в теме ${def.name}`;
          heroImg.onload = () => heroImg.classList.remove('fading');
          setTimeout(() => heroImg.classList.remove('fading'), 220);
        }, 120);
      } else {
        heroImg.src = def.img;
      }
    }
  }

  pills.forEach(btn => btn.addEventListener('click', () => applyTheme(btn.dataset.themePick, true)));
  if (cycleBtn) {
    cycleBtn.addEventListener('click', () => {
      const idx = THEMES.findIndex(t => t.id === activeTheme);
      const next = THEMES[(idx + 1) % THEMES.length];
      applyTheme(next.id, true);
    });
  }
  applyTheme(activeTheme, false);

  // Detect visitor OS to personalize the primary hero CTA
  function detectOs() {
    const ua = navigator.userAgent.toLowerCase();
    if (ua.includes('mac os') || ua.includes('macintosh')) return 'macos';
    if (ua.includes('linux') && !ua.includes('android')) return 'linux';
    return 'windows';
  }
  const userOs = detectOs();
  document.querySelectorAll('[data-os-card]').forEach(card => {
    card.classList.toggle('highlighted', card.dataset.osCard === userOs);
  });

  // Fetch live latest release + repo stars from GitHub API
  async function loadGitHubLive() {
    try {
      const [relResp, repoResp] = await Promise.all([
        fetch(`https://api.github.com/repos/${REPO}/releases/latest`, { headers: { Accept: 'application/vnd.github+json' } }),
        fetch(`https://api.github.com/repos/${REPO}`, { headers: { Accept: 'application/vnd.github+json' } })
      ]);

      if (repoResp.ok) {
        const repoData = await repoResp.json();
        const starsEl = document.getElementById('ghStarsLabel');
        if (starsEl && typeof repoData.stargazers_count === 'number') {
          starsEl.textContent = repoData.stargazers_count > 0 ? `★ ${repoData.stargazers_count}` : 'GitHub';
        }
      }

      if (!relResp.ok) throw new Error('Release API unavailable');
      const rel = await relResp.json();
      const tag = rel.tag_name || 'v3.3.0';
      const assets = Array.isArray(rel.assets) ? rel.assets : [];

      const findAsset = pred => assets.find(a => a && a.name && pred(a.name.toLowerCase()));
      const winSetup = findAsset(n => n.includes('setup') && n.endsWith('.exe'));
      const winPort  = findAsset(n => !n.includes('setup') && n.endsWith('.exe'));
      const linApp   = findAsset(n => n.endsWith('.appimage'));
      const linDeb   = findAsset(n => n.endsWith('.deb'));
      const linRpm   = findAsset(n => n.endsWith('.rpm'));
      const macArm   = findAsset(n => n.includes('arm64') && n.endsWith('.dmg'));
      const macX64   = findAsset(n => n.includes('x64') && n.endsWith('.dmg'));
      const shaFile  = findAsset(n => n.includes('sha256'));

      const setHref = (id, asset) => {
        const el = document.getElementById(id);
        if (el && asset?.browser_download_url) el.href = asset.browser_download_url;
      };
      setHref('dlWinSetup', winSetup);
      setHref('dlWinPortable', winPort);
      setHref('dlLinuxAppImage', linApp);
      setHref('dlLinuxDeb', linDeb);
      setHref('dlLinuxRpm', linRpm);
      setHref('dlMacArm', macArm);
      setHref('dlMacX64', macX64);
      setHref('shaLink', shaFile);

      const navChip = document.getElementById('navVersionChip');
      const heroRel = document.getElementById('heroReleaseText');
      const dlVer = document.getElementById('dlSectionVersion');
      const rnTitle = document.getElementById('rnTitle');
      const rnBody = document.getElementById('rnBody');
      const relLink = document.getElementById('releasePageLink');

      if (navChip) navChip.textContent = tag;
      if (heroRel) heroRel.textContent = `Актуальный релиз ${tag} · Windows / Linux / macOS`;
      if (dlVer) dlVer.textContent = tag;
      if (rnTitle) rnTitle.textContent = rel.name || `DL Launcher ${tag}`;
      if (relLink && rel.html_url) relLink.href = rel.html_url;
      if (rnBody) {
        rnBody.textContent = (rel.body && rel.body.trim())
          ? rel.body.trim()
          : '• 16 живых атмосферных тем + Live-редактор JSON-тем\n• Автообновление в 1 клик через GitHub Releases API\n• Экспорт и импорт модпаков .dlpack двойным кликом\n• Чистая структура папки установки: DLLauncher.exe, data/, game/';
      }

      // Personalize primary CTA button to visitor's OS + live file size
      const primaryBtn = document.getElementById('primaryDownloadBtn');
      const primaryLbl = document.getElementById('primaryDownloadLabel');
      const fmtMb = a => (a && a.size > 0) ? ` (${(a.size / (1024 * 1024)).toFixed(1)} МБ)` : '';
      if (primaryBtn && primaryLbl) {
        if (userOs === 'macos' && macArm) {
          primaryBtn.href = macArm.browser_download_url;
          primaryLbl.textContent = `Скачать для macOS${fmtMb(macArm)}`;
        } else if (userOs === 'linux' && linApp) {
          primaryBtn.href = linApp.browser_download_url;
          primaryLbl.textContent = `Скачать для Linux (.AppImage)${fmtMb(linApp)}`;
        } else if (winSetup) {
          primaryBtn.href = winSetup.browser_download_url;
          primaryLbl.textContent = `Скачать для Windows${fmtMb(winSetup)}`;
        }
      }

      // Total downloads counter if > 20
      const totalDl = assets.reduce((sum, a) => sum + (a.download_count || 0), 0);
      if (totalDl >= 20) {
        const valEl = document.getElementById('statDownloads');
        const lblEl = document.getElementById('statDownloadsLbl');
        if (valEl) valEl.textContent = totalDl.toLocaleString('ru-RU');
        if (lblEl) lblEl.textContent = `Скачиваний релиза ${tag}`;
      }
    } catch {
      const rnBody = document.getElementById('rnBody');
      if (rnBody) {
        rnBody.textContent = '• 16 живых атмосферных тем + Live-редактор кастомных JSON-тем\n• Автообновление в 1 клик через GitHub Releases API\n• Готовые сборки под Windows, Linux (.AppImage/.deb/.rpm) и macOS (.dmg)\n• Шаринг модпаков .dlpack двойным кликом и чистая папка из 3 элементов';
      }
    }
  }
  loadGitHubLive();

  // Copy bash command buttons
  document.querySelectorAll('.copy-btn').forEach(btn => {
    btn.addEventListener('click', async () => {
      const target = document.getElementById(btn.dataset.copyTarget);
      if (!target) return;
      try {
        await navigator.clipboard.writeText(target.textContent.trim());
        const prev = btn.textContent;
        btn.textContent = 'Скопировано ✓';
        setTimeout(() => { btn.textContent = prev; }, 1600);
      } catch { /* ignore */ }
    });
  });

  // Fullscreen Lightbox for feature screenshots
  const lightbox = document.getElementById('lightbox');
  const lbImg = document.getElementById('lightboxImg');
  const lbCap = document.getElementById('lightboxCaption');
  const lbClose = document.getElementById('lightboxClose');

  document.querySelectorAll('[data-lightbox]').forEach(trigger => {
    trigger.addEventListener('click', () => {
      lbImg.src = trigger.dataset.lightbox;
      lbImg.alt = trigger.dataset.caption || '';
      lbCap.textContent = trigger.dataset.caption || '';
      lightbox.hidden = false;
    });
  });
  const closeLb = () => { lightbox.hidden = true; };
  if (lbClose) lbClose.addEventListener('click', closeLb);
  if (lightbox) lightbox.addEventListener('click', e => { if (e.target === lightbox) closeLb(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && !lightbox.hidden) closeLb(); });
})();
