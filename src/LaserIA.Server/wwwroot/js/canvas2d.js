export class Canvas2DRenderer {
  constructor(canvas, onJobMoved) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d');
    this.onJobMoved = onJobMoved;

    this.bedW = 400;
    this.bedH = 400;
    this.segments = [];
    this.cutPolygon = [];
    this.cutPolygons = [];
    this.bounds = null;

    this.showCamera = true;
    this.showTravels = true;
    this.cameraOpacity = 0.45;
    this.cameraImg = null;

    this.laserX = 0;
    this.laserY = 0;
    this.trail = [];
    this._workspaceSig = '';

    // Camera view transform: screenX = offsetX + worldX * scale; screenY = offsetY - worldY * scale (Y-up!)
    this.scale = 1.6;
    this.offsetX = 60;
    this.offsetY = 520;

    this.isPanning = false;
    this.isDraggingJob = false;
    this.dragAccum = { dx: 0, dy: 0 };
    this.lastMouse = { x: 0, y: 0 };

    this._bindEvents();
    this.fitToBed();
  }

  setWorkspace(state) {
    this.bedW = state.bedWidthMm || 400;
    this.bedH = state.bedHeightMm || 400;
    const nextSegs = state.segments || [];
    const nextBounds = state.snapshot?.drawingBounds || null;
    const sig = nextBounds?.isValid
      ? `${nextBounds.minX.toFixed(3)},${nextBounds.minY.toFixed(3)},${nextBounds.maxX.toFixed(3)},${nextBounds.maxY.toFixed(3)},${nextSegs.length}`
      : `empty,${nextSegs.length}`;
    if (sig !== this._workspaceSig) {
      this._workspaceSig = sig;
      this.trail = [];
    }
    this.segments = nextSegs;
    this.cutPolygon = state.cutAroundPolygon || [];
    this.cutPolygons = state.cutAroundPolygons?.length
      ? state.cutAroundPolygons
      : (this.cutPolygon.length >= 3 ? [this.cutPolygon] : []);
    this.bounds = nextBounds;
    this.render();
  }

  setLaserPosition(x, y, isRunning) {
    this.laserX = x;
    this.laserY = y;
    if (isRunning) {
      this.trail.push({ x, y });
      if (this.trail.length > 2500) this.trail.shift();
    } else if (this.trail.length > 0 && !isRunning) {
      // keep trail until next clear
    }
    this.render();
  }

  clearTrail() {
    this.trail = [];
    this.render();
  }

  refreshCameraFrame() {
    const img = new Image();
    img.onload = () => {
      this.cameraImg = img;
      this.render();
    };
    img.src = `/api/camera/frame.jpg?t=${Date.now()}`;
  }

  fitToBed() {
    const rect = this.canvas.getBoundingClientRect();
    const w = Math.max(300, rect.width || this.canvas.clientWidth || 800);
    const h = Math.max(300, rect.height || this.canvas.clientHeight || 600);
    const pad = 48;
    this.scale = Math.min((w - pad * 2) / this.bedW, (h - pad * 2) / this.bedH);
    this.offsetX = (w - this.bedW * this.scale) * 0.5;
    this.offsetY = h - (h - this.bedH * this.scale) * 0.5;
    this.render();
  }

  worldToScreen(wx, wy) {
    return [this.offsetX + wx * this.scale, this.offsetY - wy * this.scale];
  }

  screenToWorld(sx, sy) {
    return [(sx - this.offsetX) / this.scale, (this.offsetY - sy) / this.scale];
  }

  _bindEvents() {
    window.addEventListener('resize', () => this.render());

    this.canvas.addEventListener('wheel', (e) => {
      e.preventDefault();
      const rect = this.canvas.getBoundingClientRect();
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      const [wx, wy] = this.screenToWorld(mx, my);
      const factor = e.deltaY < 0 ? 1.14 : 0.88;
      this.scale = Math.max(0.15, Math.min(40, this.scale * factor));
      this.offsetX = mx - wx * this.scale;
      this.offsetY = my + wy * this.scale;
      this.render();
    }, { passive: false });

    this.canvas.addEventListener('mousedown', (e) => {
      const rect = this.canvas.getBoundingClientRect();
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      this.lastMouse = { x: mx, y: my };

      if (e.button === 0 && !e.shiftKey && this.bounds?.isValid) {
        const [wx, wy] = this.screenToWorld(mx, my);
        if (wx >= this.bounds.minX && wx <= this.bounds.maxX && wy >= this.bounds.minY && wy <= this.bounds.maxY) {
          this.isDraggingJob = true;
          this.dragAccum = { dx: 0, dy: 0 };
          this.canvas.style.cursor = 'grabbing';
          return;
        }
      }
      this.isPanning = true;
      this.canvas.style.cursor = 'move';
    });

    window.addEventListener('mousemove', (e) => {
      if (!this.isPanning && !this.isDraggingJob) return;
      const rect = this.canvas.getBoundingClientRect();
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;
      const dxPx = mx - this.lastMouse.x;
      const dyPx = my - this.lastMouse.y;
      this.lastMouse = { x: mx, y: my };

      if (this.isPanning) {
        this.offsetX += dxPx;
        this.offsetY += dyPx;
        this.render();
      } else if (this.isDraggingJob) {
        this.dragAccum.dx += dxPx / this.scale;
        this.dragAccum.dy += -dyPx / this.scale;
        this.render();
      }
    });

    window.addEventListener('mouseup', () => {
      if (this.isDraggingJob) {
        const { dx, dy } = this.dragAccum;
        this.isDraggingJob = false;
        this.dragAccum = { dx: 0, dy: 0 };
        this.canvas.style.cursor = 'default';
        if (Math.hypot(dx, dy) > 0.3 && this.onJobMoved) {
          this.onJobMoved(dx, dy);
        } else {
          this.render();
        }
      }
      if (this.isPanning) {
        this.isPanning = false;
        this.canvas.style.cursor = 'default';
      }
    });
  }

  render() {
    if (this.canvas.classList.contains('hidden')) return;
    const dpr = window.devicePixelRatio || 1;
    const rect = this.canvas.getBoundingClientRect();
    const w = Math.max(100, Math.floor(rect.width));
    const h = Math.max(100, Math.floor(rect.height));

    if (this.canvas.width !== w * dpr || this.canvas.height !== h * dpr) {
      this.canvas.width = w * dpr;
      this.canvas.height = h * dpr;
    }

    const ctx = this.ctx;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.fillStyle = '#070b14';
    ctx.fillRect(0, 0, w, h);

    // Bed rectangle
    const [bx0, byBottom] = this.worldToScreen(0, 0);
    const [bx1, byTop] = this.worldToScreen(this.bedW, this.bedH);
    const bwPx = bx1 - bx0;
    const bhPx = byBottom - byTop;

    ctx.fillStyle = '#0f172a';
    ctx.fillRect(bx0, byTop, bwPx, bhPx);

    // Calibrated Camera Overlay inside bed
    if (this.showCamera && this.cameraImg) {
      ctx.save();
      ctx.globalAlpha = this.cameraOpacity;
      ctx.drawImage(this.cameraImg, bx0, byTop, bwPx, bhPx);
      ctx.restore();
    }

    // Dynamic Grid
    const stepMm = this.scale < 1.2 ? 50 : this.scale < 4 ? 10 : 5;
    ctx.lineWidth = 1;
    ctx.font = '10px Consolas, monospace';
    ctx.fillStyle = '#64748b';

    for (let x = 0; x <= this.bedW; x += stepMm) {
      const [sx] = this.worldToScreen(x, 0);
      ctx.strokeStyle = x % 50 === 0 ? 'rgba(148,163,184,0.22)' : 'rgba(148,163,184,0.08)';
      ctx.beginPath();
      ctx.moveTo(sx, byTop);
      ctx.lineTo(sx, byBottom);
      ctx.stroke();
      if (x % (stepMm * 2) === 0 || stepMm >= 50)
        ctx.fillText(`${x}`, sx + 2, byBottom + 12);
    }

    for (let y = 0; y <= this.bedH; y += stepMm) {
      const [, sy] = this.worldToScreen(0, y);
      ctx.strokeStyle = y % 50 === 0 ? 'rgba(148,163,184,0.22)' : 'rgba(148,163,184,0.08)';
      ctx.beginPath();
      ctx.moveTo(bx0, sy);
      ctx.lineTo(bx1, sy);
      ctx.stroke();
      if (y % (stepMm * 2) === 0 || stepMm >= 50)
        ctx.fillText(`${y}`, bx0 - 26, sy + 3);
    }

    // Bed border & origin axes
    ctx.strokeStyle = '#334155';
    ctx.lineWidth = 1.5;
    ctx.strokeRect(bx0, byTop, bwPx, bhPx);

    // Axes X (red) and Y (green)
    ctx.lineWidth = 2;
    ctx.strokeStyle = '#ef4444';
    ctx.beginPath(); ctx.moveTo(bx0, byBottom); ctx.lineTo(bx0 + 35, byBottom); ctx.stroke();
    ctx.strokeStyle = '#10b981';
    ctx.beginPath(); ctx.moveTo(bx0, byBottom); ctx.lineTo(bx0, byBottom - 35); ctx.stroke();

    // Job segments (with drag preview offset)
    const dx = this.isDraggingJob ? this.dragAccum.dx : 0;
    const dy = this.isDraggingJob ? this.dragAccum.dy : 0;

    // Used Bed Area Highlight (drawn live under the job as it moves)
    let areaInfo = null;
    if (this.bounds?.isValid) {
      const minX = this.bounds.minX + dx;
      const maxX = this.bounds.maxX + dx;
      const minY = this.bounds.minY + dy;
      const maxY = this.bounds.maxY + dy;
      const outOfBed = minX < -0.05 || minY < -0.05 || maxX > this.bedW + 0.05 || maxY > this.bedH + 0.05;
      const [xMin, yBot] = this.worldToScreen(minX, minY);
      const [xMax, yTop] = this.worldToScreen(maxX, maxY);
      areaInfo = { minX, maxX, minY, maxY, outOfBed, xMin, xMax, yTop, yBot };

      ctx.save();
      ctx.fillStyle = outOfBed
        ? 'rgba(239, 68, 68, 0.15)'
        : `rgba(16, 185, 129, ${this.isDraggingJob ? 0.14 : 0.08})`;
      if (this.cutPolygons.length > 0) {
        for (const poly of this.cutPolygons) {
          if (poly.length < 3) continue;
          ctx.beginPath();
          const [f0x, f0y] = this.worldToScreen(poly[0].x + dx, poly[0].y + dy);
          ctx.moveTo(f0x, f0y);
          for (let i = 1; i < poly.length; i++) {
            const [fx, fy] = this.worldToScreen(poly[i].x + dx, poly[i].y + dy);
            ctx.lineTo(fx, fy);
          }
          ctx.closePath();
          ctx.fill();
        }
      } else {
        ctx.fillRect(xMin, yTop, xMax - xMin, yBot - yTop);
      }
      ctx.restore();
    }

    for (let i = 0; i < this.segments.length; i++) {
      const s = this.segments[i];
      if (s.k === 0 && !this.showTravels) continue;
      if (i === 0 && s.k === 0 && Math.abs(s.x1) < 1e-6 && Math.abs(s.y1) < 1e-6) continue;

      const [sx1, sy1] = this.worldToScreen(s.x1 + dx, s.y1 + dy);
      const [sx2, sy2] = this.worldToScreen(s.x2 + dx, s.y2 + dy);

      if (s.k === 0) {
        ctx.strokeStyle = 'rgba(56, 189, 248, 0.18)';
        ctx.lineWidth = 0.8;
      } else if (s.k === 2) {
        ctx.strokeStyle = '#f97316';
        ctx.lineWidth = 1.8;
      } else {
        ctx.strokeStyle = s.c || '#38bdf8';
        ctx.globalAlpha = 0.35 + 0.65 * (s.p || 0.7);
        ctx.lineWidth = 1.3;
      }

      ctx.beginPath();
      ctx.moveTo(sx1, sy1);
      ctx.lineTo(sx2, sy2);
      ctx.stroke();
      ctx.globalAlpha = 1;
    }

    // CutAround Polygon(s) highlight
    if (this.cutPolygons.length > 0) {
      ctx.save();
      ctx.setLineDash([6, 4]);
      ctx.strokeStyle = '#fb923c';
      ctx.lineWidth = 2;
      for (const poly of this.cutPolygons) {
        if (poly.length < 2) continue;
        ctx.beginPath();
        const [p0x, p0y] = this.worldToScreen(poly[0].x + dx, poly[0].y + dy);
        ctx.moveTo(p0x, p0y);
        for (let i = 1; i < poly.length; i++) {
          const [px, py] = this.worldToScreen(poly[i].x + dx, poly[i].y + dy);
          ctx.lineTo(px, py);
        }
        ctx.closePath();
        ctx.stroke();
      }
      ctx.restore();
    }

    // Job Bounding Box, Corner Brackets & Live Used Bed Area Label
    if (areaInfo) {
      const { minX, maxX, minY, maxY, outOfBed, xMin, xMax, yTop, yBot } = areaInfo;
      const boxColor = outOfBed ? 'rgba(248, 113, 113, 0.95)' : 'rgba(52, 211, 153, 0.85)';

      ctx.save();
      ctx.setLineDash([4, 4]);
      ctx.strokeStyle = boxColor;
      ctx.lineWidth = 1.2;
      ctx.strokeRect(xMin, yTop, xMax - xMin, yBot - yTop);

      // Solid 8px L-shaped corner brackets
      ctx.setLineDash([]);
      ctx.lineWidth = 2.2;
      const bLen = Math.min(8, Math.max(2, Math.min(xMax - xMin, yBot - yTop) * 0.35));
      ctx.beginPath();
      ctx.moveTo(xMin, yTop + bLen); ctx.lineTo(xMin, yTop); ctx.lineTo(xMin + bLen, yTop);
      ctx.moveTo(xMax - bLen, yTop); ctx.lineTo(xMax, yTop); ctx.lineTo(xMax, yTop + bLen);
      ctx.moveTo(xMin, yBot - bLen); ctx.lineTo(xMin, yBot); ctx.lineTo(xMin + bLen, yBot);
      ctx.moveTo(xMax - bLen, yBot); ctx.lineTo(xMax, yBot); ctx.lineTo(xMax, yBot - bLen);
      ctx.stroke();

      // Live used bed area pill badge
      const wMm = maxX - minX;
      const hMm = maxY - minY;
      const label = `${outOfBed ? '⚠ FORA DA MESA • ' : 'Área: '}${wMm.toFixed(1)}×${hMm.toFixed(1)} mm (${(wMm / 10).toFixed(1)}×${(hMm / 10).toFixed(1)} cm)  X ${minX.toFixed(1)}–${maxX.toFixed(1)} • Y ${minY.toFixed(1)}–${maxY.toFixed(1)}`;
      ctx.font = '600 11px Consolas, monospace';
      const padX = 7;
      const boxW = ctx.measureText(label).width + padX * 2;
      const boxH = 19;
      const pillX = Math.max(4, Math.min(w - boxW - 4, (xMin + xMax) * 0.5 - boxW * 0.5));
      const pillY = yTop > 28 ? yTop - boxH - 6 : yBot + 6;
      ctx.fillStyle = outOfBed ? 'rgba(127, 29, 29, 0.92)' : 'rgba(15, 23, 42, 0.9)';
      ctx.strokeStyle = boxColor;
      ctx.lineWidth = 1;
      ctx.beginPath();
      if (ctx.roundRect) ctx.roundRect(pillX, pillY, boxW, boxH, 5);
      else ctx.rect(pillX, pillY, boxW, boxH);
      ctx.fill();
      ctx.stroke();
      ctx.fillStyle = outOfBed ? '#fecaca' : '#a7f3d0';
      ctx.fillText(label, pillX + padX, pillY + 13.5);
      ctx.restore();
    }

    // Live trail
    if (this.trail.length > 1) {
      ctx.strokeStyle = 'rgba(16, 185, 129, 0.75)';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      const [t0x, t0y] = this.worldToScreen(this.trail[0].x, this.trail[0].y);
      ctx.moveTo(t0x, t0y);
      for (let i = 1; i < this.trail.length; i++) {
        const [tx, ty] = this.worldToScreen(this.trail[i].x, this.trail[i].y);
        ctx.lineTo(tx, ty);
      }
      ctx.stroke();
    }

    // Laser Head Crosshair
    const [lx, ly] = this.worldToScreen(this.laserX, this.laserY);
    ctx.strokeStyle = '#ef4444';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.arc(lx, ly, 6, 0, Math.PI * 2);
    ctx.moveTo(lx - 11, ly); ctx.lineTo(lx + 11, ly);
    ctx.moveTo(lx, ly - 11); ctx.lineTo(lx, ly + 11);
    ctx.stroke();
  }
}
