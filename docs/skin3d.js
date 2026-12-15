/* ==========================================================================
   DL LAUNCHER WEB — LIVE 3D MINECRAFT SKIN & VOXEL PEDESTAL ENGINE (60 FPS)
   Crisp pixel-art UV box rendering with Painter's depth sorting,
   articulated limbs, waving 3D cape, mouse tracking & 360 drag rotation.
   ========================================================================== */
window.DLSkin3D = (() => {
    const THEMES = {
        midnight: { accent: '#38BDF8', accent2: '#3B82F6', bg1: '#070C18', bg2: '#05070D', glow: 'rgba(56,189,248,0.34)', blockTop: '#162033', blockSide: '#0C1220', vein: '#38BDF8' },
        borealis: { accent: '#2DD4BF', accent2: '#14B8A6', bg1: '#061517', bg2: '#04090B', glow: 'rgba(45,212,191,0.34)', blockTop: '#11292B', blockSide: '#0A1719', vein: '#2DD4BF' },
        crimson:  { accent: '#F43F5E', accent2: '#E11D48', bg1: '#18080F', bg2: '#090408', glow: 'rgba(244,63,94,0.34)', blockTop: '#2B1019', blockSide: '#18090E', vein: '#FB7185' },
        sakura:   { accent: '#EC4899', accent2: '#D946EF', bg1: '#190A17', bg2: '#0A050B', glow: 'rgba(236,72,153,0.34)', blockTop: '#2A1226', blockSide: '#170A15', vein: '#F472B6' },
        emerald:  { accent: '#34D399', accent2: '#10B981', bg1: '#061610', bg2: '#030A07', glow: 'rgba(52,211,153,0.34)', blockTop: '#0F2A1F', blockSide: '#081811', vein: '#34D399' },
        gold:     { accent: '#F59E0B', accent2: '#D97706', bg1: '#171106', bg2: '#090704', glow: 'rgba(245,158,11,0.34)', blockTop: '#29200E', blockSide: '#171107', vein: '#FBBF24' },
        amethyst: { accent: '#A855F7', accent2: '#7C3AED', bg1: '#120A1D', bg2: '#07040C', glow: 'rgba(168,85,247,0.34)', blockTop: '#211333', blockSide: '#120A1D', vein: '#C084FC' }
    };

    const SKIN_PRESETS = {
        shadow: {
            name: 'Obsidian Reaper',
            hoodDark: '#1E2128', hoodMid: '#2D323B', hoodLight: '#424854', hoodRim: '#555E6D',
            face: '#0A0C10', eye: '#38BDF8', wrapDark: '#262A32', wrapLight: '#3B414C', accent: '#38BDF8'
        },
        prism: {
            name: 'DL Prism Knight',
            hoodDark: '#12192E', hoodMid: '#1C294A', hoodLight: '#283B69', hoodRim: '#3B5696',
            face: '#E2C6AE', eye: '#38BDF8', wrapDark: '#17223B', wrapLight: '#233459', accent: '#60A5FA'
        },
        crimson: {
            name: 'Crimson Ronin',
            hoodDark: '#1C1317', hoodMid: '#2D1D24', hoodLight: '#442B35', hoodRim: '#6B3447',
            face: '#100B0D', eye: '#FB7185', wrapDark: '#25171D', wrapLight: '#3B232D', accent: '#F43F5E'
        },
        sentinel: {
            name: 'Golden Sentinel',
            hoodDark: '#1C160C', hoodMid: '#2F2413', hoodLight: '#4E3B1D', hoodRim: '#8C6828',
            face: '#120E08', eye: '#FBBF24', wrapDark: '#261D0F', wrapLight: '#3E2E16', accent: '#F59E0B'
        }
    };

    function createSkinTexture(presetKey) {
        const p = SKIN_PRESETS[presetKey] || SKIN_PRESETS.shadow;
        const c = document.createElement('canvas');
        c.width = 64; c.height = 64;
        const g = c.getContext('2d');
        const fill = (x, y, w, h, col) => { g.fillStyle = col; g.fillRect(x, y, w, h); };

        // Base fill
        fill(0, 0, 64, 64, p.hoodDark);

        // Head base (8x8 faces at UV [0..32, 0..16])
        fill(8, 0, 8, 8, p.hoodMid);   // head top
        fill(16, 0, 8, 8, p.hoodDark); // head bottom
        fill(0, 8, 32, 8, p.hoodMid);  // sides/front/back
        // Head front [8..16, 8..16]: deep hood + subtle eyes
        fill(8, 8, 8, 8, p.hoodDark);
        fill(9, 10, 6, 5, p.face);
        fill(10, 12, 1, 1, p.eye);
        fill(13, 12, 1, 1, p.eye);
        // Hood rim
        fill(8, 8, 8, 2, p.hoodLight);
        fill(9, 9, 6, 1, p.hoodMid);
        fill(8, 10, 1, 5, p.hoodMid);
        fill(15, 10, 1, 5, p.hoodMid);
        // Texture pixels on hood sides/back
        for (let y = 8; y < 16; y++) {
            for (let x = 0; x < 32; x++) {
                if (x >= 9 && x <= 14 && y >= 10 && y <= 14) continue;
                const n = ((x * 37 + y * 17) % 11);
                if (n < 2) fill(x, y, 1, 1, p.hoodLight);
                else if (n === 5) fill(x, y, 1, 1, p.hoodDark);
            }
        }

        // Torso [16..40, 16..32]
        fill(16, 16, 24, 16, p.wrapDark);
        // Front chest [20..28, 20..32]: diagonal layered cloak bands
        for (let y = 0; y < 12; y++) {
            for (let x = 0; x < 8; x++) {
                const band = (x + y) % 5;
                fill(20 + x, 20 + y, 1, 1, band === 0 ? p.hoodRim : band < 3 ? p.wrapLight : p.wrapDark);
            }
        }
        // Accent core stripe on chest + belt
        fill(20, 28, 8, 1, p.accent);
        fill(23, 27, 2, 2, p.accent);

        // Right Leg [0..16, 16..32] & Left Leg [16..32, 48..64]
        const paintLimb = (ox, oy) => {
            fill(ox, oy, 16, 16, p.hoodDark);
            for (let y = 4; y < 16; y++) {
                for (let x = 0; x < 16; x++) {
                    const m = (x * 13 + y * 29) % 9;
                    if (m < 2) fill(ox + x, oy + y, 1, 1, p.hoodMid);
                    else if (m === 7) fill(ox + x, oy + y, 1, 1, p.wrapLight);
                }
            }
            // Boots highlight
            fill(ox, oy + 13, 16, 3, p.hoodMid);
            fill(ox + 4, oy + 12, 4, 1, p.accent);
        };
        paintLimb(0, 16);
        paintLimb(16, 48);

        // Right Arm [40..56, 16..32] & Left Arm [32..48, 48..64]
        const paintArm = (ox, oy) => {
            fill(ox, oy, 16, 16, p.hoodDark);
            for (let y = 4; y < 16; y++) {
                for (let x = 0; x < 16; x++) {
                    if ((x + y) % 4 === 0) fill(ox + x, oy + y, 1, 1, p.hoodMid);
                }
            }
            fill(ox, oy + 12, 16, 2, p.accent);
            fill(ox, oy + 14, 16, 2, p.hoodLight);
        };
        paintArm(40, 16);
        paintArm(32, 48);

        return c;
    }

    function createPedestalTexture(theme) {
        const c = document.createElement('canvas');
        c.width = 32; c.height = 32;
        const g = c.getContext('2d');
        g.fillStyle = theme.blockSide;
        g.fillRect(0, 0, 32, 32);

        // Top tile (16x16 at [0,0])
        g.fillStyle = theme.blockTop;
        g.fillRect(0, 0, 16, 16);
        for (let y = 0; y < 16; y++) {
            for (let x = 0; x < 16; x++) {
                if ((x === 0 || x === 15 || y === 0 || y === 15)) {
                    g.fillStyle = theme.vein;
                    g.globalAlpha = 0.72;
                    g.fillRect(x, y, 1, 1);
                } else if (x >= 3 && x <= 12 && y >= 3 && y <= 12 && (x === 3 || x === 12 || y === 3 || y === 12)) {
                    g.fillStyle = theme.vein;
                    g.globalAlpha = 0.28;
                    g.fillRect(x, y, 1, 1);
                } else if (((x * 19 + y * 31) % 7) === 0) {
                    g.fillStyle = '#FFFFFF';
                    g.globalAlpha = 0.06;
                    g.fillRect(x, y, 1, 1);
                }
            }
        }
        g.globalAlpha = 1;

        // Side strip (16x4 at [0, 16])
        g.fillStyle = theme.blockSide;
        g.fillRect(0, 16, 16, 4);
        g.fillStyle = theme.vein;
        g.fillRect(0, 17, 16, 1);
        g.globalAlpha = 0.35;
        g.fillRect(0, 16, 16, 1);
        g.globalAlpha = 1;
        return c;
    }

    // 3D math helpers
    function matRotX(a) { const c = Math.cos(a), s = Math.sin(a); return [1,0,0, 0,c,-s, 0,s,c]; }
    function matRotY(a) { const c = Math.cos(a), s = Math.sin(a); return [c,0,s, 0,1,0, -s,0,c]; }
    function matMul(a, b) {
        return [
            a[0]*b[0]+a[1]*b[3]+a[2]*b[6], a[0]*b[1]+a[1]*b[4]+a[2]*b[7], a[0]*b[2]+a[1]*b[5]+a[2]*b[8],
            a[3]*b[0]+a[4]*b[3]+a[5]*b[6], a[3]*b[1]+a[4]*b[4]+a[5]*b[7], a[3]*b[2]+a[4]*b[5]+a[5]*b[8],
            a[6]*b[0]+a[7]*b[3]+a[8]*b[6], a[6]*b[1]+a[7]*b[4]+a[8]*b[7], a[6]*b[2]+a[7]*b[5]+a[8]*b[8]
        ];
    }
    function applyMat(m, v) {
        return [
            m[0]*v[0] + m[1]*v[1] + m[2]*v[2],
            m[3]*v[0] + m[4]*v[1] + m[5]*v[2],
            m[6]*v[0] + m[7]*v[1] + m[8]*v[2]
        ];
    }
    function addV(a, b) { return [a[0]+b[0], a[1]+b[1], a[2]+b[2]]; }

    function buildBoxFaces(outFaces, tex, w, h, d, uv, partMat, partPos, camMat, shadeMul = 1) {
        const hw = w / 2, hh = h / 2, hd = d / 2;
        // 6 faces in local space (+Z is character front facing camera when yaw=0)
        const defs = [
            { name: 'front',  n: [0,0,1],  pts: [[-hw,-hh,hd],[hw,-hh,hd],[hw,hh,hd],[-hw,hh,hd]], uv: uv.front,  shade: 1.0 },
            { name: 'back',   n: [0,0,-1], pts: [[hw,-hh,-hd],[-hw,-hh,-hd],[-hw,hh,-hd],[hw,hh,-hd]], uv: uv.back,   shade: 0.72 },
            { name: 'right',  n: [-1,0,0], pts: [[-hw,-hh,-hd],[-hw,-hh,hd],[-hw,hh,hd],[-hw,hh,-hd]], uv: uv.right, shade: 0.88 },
            { name: 'left',   n: [1,0,0],  pts: [[hw,-hh,hd],[hw,-hh,-hd],[hw,hh,-hd],[hw,hh,hd]], uv: uv.left,   shade: 0.80 },
            { name: 'top',    n: [0,-1,0], pts: [[-hw,-hh,-hd],[hw,-hh,-hd],[hw,-hh,hd],[-hw,-hh,hd]], uv: uv.top,   shade: 1.05 },
            { name: 'bottom', n: [0,1,0],  pts: [[-hw,hh,hd],[hw,hh,hd],[hw,hh,-hd],[-hw,hh,-hd]], uv: uv.bottom, shade: 0.62 }
        ];

        const worldMat = matMul(camMat, partMat);
        const worldOrigin = applyMat(camMat, partPos);

        for (const f of defs) {
            const wn = applyMat(worldMat, f.n);
            if (wn[2] <= 0.02) continue; // backface cull (+Z points toward viewer)

            const wp = f.pts.map(p => addV(applyMat(worldMat, p), worldOrigin));
            const depth = (wp[0][2] + wp[1][2] + wp[2][2] + wp[3][2]) * 0.25;
            // Subtle lighting boost from front-top key light
            const light = Math.min(1.12, Math.max(0.52, (wn[2] * 0.42 - wn[1] * 0.26 + 0.56) * f.shade * shadeMul));
            outFaces.push({ tex, uv: f.uv, pts: wp, depth, light });
        }
    }

    function drawTexturedFace(ctx, face, cx, cy, scale) {
        const fov = 560;
        const proj = face.pts.map(([x, y, z]) => {
            const k = fov / (fov - z * scale * 0.35);
            return [cx + x * scale * k, cy + y * scale * k];
        });

        // Slight 1.018 bleed outward from face center to kill subpixel seams
        const mx = (proj[0][0] + proj[1][0] + proj[2][0] + proj[3][0]) * 0.25;
        const my = (proj[0][1] + proj[1][1] + proj[2][1] + proj[3][1]) * 0.25;
        const p = proj.map(([px, py]) => [mx + (px - mx) * 1.018, my + (py - my) * 1.018]);

        const [sx, sy, sw, sh] = face.uv;
        ctx.save();
        ctx.beginPath();
        ctx.moveTo(p[0][0], p[0][1]);
        ctx.lineTo(p[1][0], p[1][1]);
        ctx.lineTo(p[2][0], p[2][1]);
        ctx.lineTo(p[3][0], p[3][1]);
        ctx.closePath();
        ctx.clip();

        // Affine mapping from texture rectangle (sx,sy,sw,sh) to parallelogram (p0 -> p1, p0 -> p3)
        const ax = (p[1][0] - p[0][0]) / sw;
        const ay = (p[1][1] - p[0][1]) / sw;
        const bx = (p[3][0] - p[0][0]) / sh;
        const by = (p[3][1] - p[0][1]) / sh;
        ctx.transform(ax, ay, bx, by, p[0][0], p[0][1]);
        ctx.imageSmoothingEnabled = false;
        ctx.drawImage(face.tex, sx, sy, sw, sh, 0, 0, sw, sh);

        // Directional shade overlay
        if (face.light < 0.98) {
            ctx.fillStyle = `rgba(3, 6, 14, ${(1 - face.light) * 0.72})`;
            ctx.fillRect(0, 0, sw, sh);
        }
        ctx.restore();
    }

    function mount(canvasId) {
        const canvas = document.getElementById(canvasId);
        if (!canvas) return null;
        const ctx = canvas.getContext('2d');

        let themeKey = 'midnight';
        let skinKey = 'shadow';
        let skinTex = createSkinTexture(skinKey);
        let pedestalTex = createPedestalTexture(THEMES[themeKey]);

        let yaw = -0.36;
        let pitch = -0.11;
        let spinSpeed = 0.35;
        let isAutoSpin = false;
        let isSlim = false;
        let camBiasYaw = -0.36;
        const reduceMotion = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
        let isWalking = !reduceMotion;
        let isDragging = false;
        let lastX = 0, lastY = 0;
        let lookX = 0, lookY = 0;
        let time = 0;
        let lastTs = performance.now();

        const resize = () => {
            const dpr = Math.min(window.devicePixelRatio || 1, 2);
            const w = canvas.clientWidth || 320;
            const h = canvas.clientHeight || 380;
            canvas.width = Math.round(w * dpr);
            canvas.height = Math.round(h * dpr);
            ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        };
        resize();
        window.addEventListener('resize', resize, { passive: true });

        // Interactive 360 drag
        canvas.addEventListener('pointerdown', (e) => {
            isDragging = true;
            lastX = e.clientX;
            lastY = e.clientY;
            canvas.setPointerCapture(e.pointerId);
        });
        canvas.addEventListener('pointermove', (e) => {
            const rect = canvas.getBoundingClientRect();
            lookX = Math.max(-1, Math.min(1, ((e.clientX - rect.left) / rect.width - 0.5) * 2));
            lookY = Math.max(-1, Math.min(1, ((e.clientY - rect.top) / rect.height - 0.5) * 2));
            if (!isDragging) return;
            const dx = e.clientX - lastX;
            const dy = e.clientY - lastY;
            lastX = e.clientX;
            lastY = e.clientY;
            yaw += dx * 0.012;
            pitch = Math.max(-0.45, Math.min(0.42, pitch + dy * 0.008));
        });
        canvas.addEventListener('pointerup', () => { isDragging = false; });
        canvas.addEventListener('pointerleave', () => { isDragging = false; lookX = 0; lookY = 0; });

        function render(ts) {
            const dt = Math.min(0.05, (ts - lastTs) / 1000);
            lastTs = ts;
            time += dt;

            if (isAutoSpin && !isDragging) {
                yaw += spinSpeed * dt;
            } else if (!isDragging) {
                // Smooth subtle sway around showcase 3/4 pose + head/body follow mouse
                const targetYaw = camBiasYaw + Math.sin(time * 0.7) * 0.12 + lookX * 0.34;
                yaw += (targetYaw - yaw) * Math.min(1, dt * 4);
                const targetPitch = -0.11 + lookY * 0.12;
                pitch += (targetPitch - pitch) * Math.min(1, dt * 4);
            }

            const w = canvas.clientWidth || 320;
            const h = canvas.clientHeight || 380;
            ctx.clearRect(0, 0, w, h);

            const th = THEMES[themeKey] || THEMES.midnight;
            const cx = w * 0.5;
            const scale = Math.min(w / 24, h / 37);
            const cy = h * 0.50;

            // Soft theme aura behind character
            const aura = ctx.createRadialGradient(cx, cy, 4, cx, cy, Math.min(w, h) * 0.46);
            aura.addColorStop(0, th.glow);
            aura.addColorStop(1, 'transparent');
            ctx.fillStyle = aura;
            ctx.fillRect(0, 0, w, h);

            // Walking / breathing kinematics
            const bob = isWalking ? Math.abs(Math.sin(time * 4.2)) * -0.45 : Math.sin(time * 2.1) * 0.25;
            const stride = isWalking ? Math.sin(time * 4.2) * 0.52 : Math.sin(time * 2.1) * 0.05;
            const armSwing = isWalking ? Math.sin(time * 4.2) * 0.46 : Math.sin(time * 2.1) * 0.07;

            const camMat = matMul(matRotX(pitch), matRotY(yaw));
            const faces = [];

            // 1. Rotating 3D Voxel Pedestal directly beneath feet (center y = +14.5 + 2)
            const pedMat = matRotY(time * 0.35);
            const pedUv = {
                top: [0, 0, 16, 16], bottom: [0, 0, 16, 16],
                front: [0, 16, 16, 4], back: [0, 16, 16, 4], left: [0, 16, 16, 4], right: [0, 16, 16, 4]
            };
            buildBoxFaces(faces, pedestalTex, 15.5, 3.6, 15.5, pedUv, pedMat, [0, 14.3, 0], camMat, 1.0);

            // 2. Character Parts (Minecraft units: head 8x8x8, torso 8x12x4, arms 4x12x4, legs 4x12x4)
            // Pivot offset y so feet rest cleanly on pedestal top (~y = 12.5)
            // Torso center y = 0 + bob
            buildBoxFaces(faces, skinTex, 8, 12, 4, {
                top: [20,16,8,4], bottom: [28,16,8,4],
                right: [16,20,4,12], front: [20,20,8,12], left: [28,20,4,12], back: [32,20,8,12]
            }, matRotY(0), [0, bob, 0], camMat);

            // Head (looks smoothly toward cursor!)
            const headMat = matMul(matRotY(lookX * 0.32 + Math.sin(time * 1.4) * 0.06), matRotX(-lookY * 0.22));
            buildBoxFaces(faces, skinTex, 8, 8, 8, {
                top: [8,0,8,8], bottom: [16,0,8,8],
                right: [0,8,8,8], front: [8,8,8,8], left: [16,8,8,8], back: [24,8,8,8]
            }, headMat, [0, -10 + bob, 0], camMat);

            // Right Arm (supports Classic 4px & Slim 3px)
            const armW = isSlim ? 3 : 4;
            const armOffsetX = isSlim ? 5.5 : 6;
            const rArmRot = matRotX(armSwing);
            const rArmPos = addV([armOffsetX, -5 + bob, 0], applyMat(rArmRot, [0, 5, 0]));
            buildBoxFaces(faces, skinTex, armW, 12, 4, {
                top: [44,16,4,4], bottom: [48,16,4,4],
                right: [40,20,4,12], front: [44,20,4,12], left: [48,20,4,12], back: [52,20,4,12]
            }, rArmRot, rArmPos, camMat);

            // Left Arm
            const lArmRot = matRotX(-armSwing);
            const lArmPos = addV([-armOffsetX, -5 + bob, 0], applyMat(lArmRot, [0, 5, 0]));
            buildBoxFaces(faces, skinTex, armW, 12, 4, {
                top: [36,48,4,4], bottom: [40,48,4,4],
                right: [32,52,4,12], front: [36,52,4,12], left: [40,52,4,12], back: [44,52,4,12]
            }, lArmRot, lArmPos, camMat);

            // Right Leg (pivots from hip y = 6)
            const rLegRot = matRotX(-stride);
            const rLegPos = addV([2, 6 + bob, 0], applyMat(rLegRot, [0, 5.8, 0]));
            buildBoxFaces(faces, skinTex, 4, 12, 4, {
                top: [4,16,4,4], bottom: [8,16,4,4],
                right: [0,20,4,12], front: [4,20,4,12], left: [8,20,4,12], back: [12,20,4,12]
            }, rLegRot, rLegPos, camMat);

            // Left Leg
            const lLegRot = matRotX(stride);
            const lLegPos = addV([-2, 6 + bob, 0], applyMat(lLegRot, [0, 5.8, 0]));
            buildBoxFaces(faces, skinTex, 4, 12, 4, {
                top: [20,48,4,4], bottom: [24,48,4,4],
                right: [16,52,4,12], front: [20,52,4,12], left: [24,52,4,12], back: [28,52,4,12]
            }, lLegRot, lLegPos, camMat);

            // 3. Waving 3D Cape attached to upper back
            const capeAngle = -(isWalking ? 0.34 + Math.sin(time * 4.2) * 0.14 : 0.16 + Math.sin(time * 2.1) * 0.05);
            const capeRot = matRotX(capeAngle);
            const capePos = addV([0, -5.2 + bob, -2.2], applyMat(capeRot, [0, 7.2, -0.5]));
            buildBoxFaces(faces, skinTex, 7.6, 13.5, 0.9, {
                top: [20,20,8,4], bottom: [20,20,8,4],
                right: [20,20,4,12], front: [20,20,8,12], left: [20,20,4,12], back: [32,20,8,12]
            }, capeRot, capePos, camMat, 0.92);

            // Painter's depth sort (farthest first -> nearest last)
            faces.sort((a, b) => a.depth - b.depth);
            for (const f of faces) {
                drawTexturedFace(ctx, f, cx, cy, scale);
            }

            requestAnimationFrame(render);
        }

        requestAnimationFrame(render);

        return {
            setTheme(key) {
                if (!THEMES[key]) return THEMES.midnight;
                themeKey = key;
                pedestalTex = createPedestalTexture(THEMES[key]);
                return THEMES[key];
            },
            setSkin(key) {
                skinKey = key;
                skinTex = createSkinTexture(key);
                return (SKIN_PRESETS[key] || SKIN_PRESETS.shadow).name;
            },
            toggleWalk() { isWalking = !isWalking; return isWalking; },
            toggleSpin() { isAutoSpin = !isAutoSpin; return isAutoSpin; },
            setSpin(on) { isAutoSpin = !!on; return isAutoSpin; },
            setAngle(y, p) { isAutoSpin = false; camBiasYaw = y; yaw = y; if (typeof p === 'number') pitch = p; },
            setSlim(slim) { isSlim = !!slim; return isSlim; },
            resize() { resize(); },
            getThemes() { return THEMES; }
        };
    }

    return { mount };
})();