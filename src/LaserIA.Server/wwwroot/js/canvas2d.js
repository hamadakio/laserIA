export class Canvas2DRenderer {
  constructor(canvas, onJobMoved, onJobTransform, onInnerCutDrawn, onInnerCutRemoveAt) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d');
    this.onJobMoved = onJobMoved;
    this.onJobTransform = onJobTransform;
    this.onInnerCutDrawn = onInnerCutDrawn;
    this.onInnerCutRemoveAt = onInnerCutRemoveAt;

    this.bedW = 400;
    this.bedH = 400;
    this.segments = [];
    this.cutPolygon = [];
    this.cutPolygons = [];
    this.cutInnerCount = 0;
    this.bounds = null;

    this.innerCutMode = null; // null | 'select' | 'rect' | 'circle'
    this.innerCutDrawMode = false;
    this.innerCutShape = 0;
    this.innerCutDraft = null;
    this.innerCutCandidates = [];
    this.hoveredCandidateIdx = -1;
    this.hoveredInnerIdx = -1;
    this.stampSizeMm = { w: 0, h: 0 };

    this.showCamera = true;
    this.showJigOverlay = true;
    this.showTravels = false;
    this.cameraOpacity = 0.45;
    this.cameraImg = null;
    this.activeJig = null;
    this.activeJigSlots = [];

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
    this.isScalingJob = false;
    this.isRotatingJob = false;
    this.scaleState = null;
    this.rotateState = null;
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
    this.cutInnerCount = Number(state.cutAroundInnerCount || 0);
    this.bounds = nextBounds;
    this.activeJig = state.activeJig || null;
    this.activeJigSlots = Array.isArray(state.activeJigSlots) ? state.activeJigSlots : [];
    this.render();
  }

  setInnerCutMode(mode, candidates = null) {
    this.innerCutMode = mode || null;
    this.innerCutDrawMode = this.innerCutMode === 'rect' || this.innerCutMode === 'circle';
    this.innerCutShape = this.innerCutMode === 'circle' ? 1 : 0;
    this.innerCutDraft = null;
    this.hoveredCandidateIdx = -1;
    this.hoveredInnerIdx = -1;
    if (Array.isArray(candidates)) this.innerCutCandidates = candidates;
    if (!this.innerCutMode) {
      this.canvas.style.cursor = 'default';
    } else if (this.innerCutMode === 'select') {
      this.canvas.style.cursor = 'default';
    } else {
      this.canvas.style.cursor = 'crosshair';
    }
    this.render();
  }

  setInnerCutCandidates(candidates) {
    this.innerCutCandidates = Array.isArray(candidates) ? candidates : [];
    this.hoveredCandidateIdx = -1;
    this.render();
  }

  setInnerCutDrawMode(enabled, shape = 0) {
    this.setInnerCutMode(enabled ? (Number(shape) === 1 ? 'circle' : 'rect') : null);
  }

  _pointInPoly(px, py, poly) {
    let inside = false;
    for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
      const xi = poly[i].x, yi = poly[i].y;
      const xj = poly[j].x, yj = poly[j].y;
      const intersect = ((yi > py) !== (yj > py)) &&
        (px < (xj - xi) * (py - yi) / ((yj - yi) === 0 ? 1e-12 : (yj - yi)) + xi);
      if (intersect) inside = !inside;
    }
    return inside;
  }

  _hitTestInnerCut(wx, wy) {
    for (let i = 0; i < Math.min(this.cutInnerCount, this.cutPolygons.length); i++) {
      const poly = this.cutPolygons[i];
      if (poly.length >= 3 && this._pointInPoly(wx, wy, poly)) return i;
    }
    return -1;
  }

  _hitTestCandidate(wx, wy) {
    let bestIdx = -1;
    let bestArea = Infinity;
    for (let i = 0; i < this.innerCutCandidates.length; i++) {
      const c = this.innerCutCandidates[i];
      if (c.points?.length >= 3 && this._pointInPoly(wx, wy, c.points)) {
        const area = Number(c.areaMm2 || 0) || 1e9;
        if (area < bestArea) {
          bestArea = area;
          bestIdx = i;
        }
      }
    }
    return bestIdx;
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

  _getHandles() {
    if (!this.bounds?.isValid) return null;
    const [xMin, yBot] = this.worldToScreen(this.bounds.minX, this.bounds.minY);
    const [xMax, yTop] = this.worldToScreen(this.bounds.maxX, this.bounds.maxY);
    return {
      tl: { x: xMin, y: yTop, cursor: 'nwse-resize', anchorX: this.bounds.maxX, anchorY: this.bounds.minY, cornerX: this.bounds.minX, cornerY: this.bounds.maxY },
      tr: { x: xMax, y: yTop, cursor: 'nesw-resize', anchorX: this.bounds.minX, anchorY: this.bounds.minY, cornerX: this.bounds.maxX, cornerY: this.bounds.maxY },
      bl: { x: xMin, y: yBot, cursor: 'nesw-resize', anchorX: this.bounds.maxX, anchorY: this.bounds.maxY, cornerX: this.bounds.minX, cornerY: this.bounds.minY },
      br: { x: xMax, y: yBot, cursor: 'nwse-resize', anchorX: this.bounds.minX, anchorY: this.bounds.maxY, cornerX: this.bounds.maxX, cornerY: this.bounds.minY },
      rot: { x: (xMin + xMax) * 0.5, y: yTop - 24, stemY: yTop, cursor: 'grab' }
    };
  }

  _hitTestHandle(mx, my) {
    const h = this._getHandles();
    if (!h) return null;
    if (Math.hypot(mx - h.rot.x, my - h.rot.y) <= 11) return { kind: 'rot', ...h.rot };
    for (const key of ['tl', 'tr', 'bl', 'br']) {
      if (Math.hypot(mx - h[key].x, my - h[key].y) <= 10) return { kind: key, ...h[key] };
    }
    return null;
  }

  _mapWorldPoint(wx, wy) {
    if (this.isDraggingJob) {
      return [wx + this.dragAccum.dx, wy + this.dragAccum.dy];
    }
    if (this.isScalingJob && this.scaleState) {
      const { anchorX, anchorY, factor } = this.scaleState;
      return [anchorX + (wx - anchorX) * factor, anchorY + (wy - anchorY) * factor];
    }
    if (this.isRotatingJob && this.rotateState) {
      const { cx, cy, cos, sin } = this.rotateState;
      const px = wx - cx;
      const py = wy - cy;
      return [cx + px * cos - py * sin, cy + px * sin + py * cos];
    }
    return [wx, wy];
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

      if (this.innerCutMode === 'select' && e.button === 0) {
        const [wx, wy] = this.screenToWorld(mx, my);
        const activeIdx = this._hitTestInnerCut(wx, wy);
        if (activeIdx >= 0 && this.onInnerCutRemoveAt) {
          this.onInnerCutRemoveAt(wx, wy);
          return;
        }
        const candIdx = this._hitTestCandidate(wx, wy);
        if (candIdx >= 0 && this.onInnerCutDrawn) {
          const cand = this.innerCutCandidates[candIdx];
          this.onInnerCutDrawn({ shape: 3, points: cand.points });
          return;
        }
      }

      if (this.innerCutDrawMode && e.button === 0) {
        const [wx, wy] = this.screenToWorld(mx, my);
        this.innerCutDraft = { x1: wx, y1: wy, x2: wx, y2: wy };
        this.canvas.style.cursor = 'crosshair';
        this.render();
        return;
      }

      if (e.button === 0 && this.bounds?.isValid) {
        const hit = this._hitTestHandle(mx, my);
        if (hit) {
          const [wx, wy] = this.screenToWorld(mx, my);
          if (hit.kind === 'rot') {
            const cx = (this.bounds.minX + this.bounds.maxX) * 0.5;
            const cy = (this.bounds.minY + this.bounds.maxY) * 0.5;
            this.isRotatingJob = true;
            this.rotateState = {
              cx, cy,
              startAngle: Math.atan2(wy - cy, wx - cx) * 180 / Math.PI,
              deltaDeg: 0,
              cos: 1,
              sin: 0
            };
            this.canvas.style.cursor = 'grabbing';
            return;
          } else {
            const startDist = Math.max(0.5, Math.hypot(hit.cornerX - hit.anchorX, hit.cornerY - hit.anchorY));
            this.isScalingJob = true;
            this.scaleState = {
              anchorX: hit.anchorX,
              anchorY: hit.anchorY,
              startDist,
              factor: 1.0
            };
            this.canvas.style.cursor = hit.cursor;
            return;
          }
        }

        if (!e.shiftKey) {
          const [wx, wy] = this.screenToWorld(mx, my);
          if (wx >= this.bounds.minX && wx <= this.bounds.maxX && wy >= this.bounds.minY && wy <= this.bounds.maxY) {
            this.isDraggingJob = true;
            this.dragAccum = { dx: 0, dy: 0 };
            this.canvas.style.cursor = 'grabbing';
            return;
          }
        }
      }
      this.isPanning = true;
      this.canvas.style.cursor = 'move';
    });

    window.addEventListener('mousemove', (e) => {
      const rect = this.canvas.getBoundingClientRect();
      const mx = e.clientX - rect.left;
      const my = e.clientY - rect.top;

      if (this.innerCutDraft) {
        const [wx, wy] = this.screenToWorld(mx, my);
        this.innerCutDraft.x2 = wx;
        this.innerCutDraft.y2 = wy;
        this.render();
        return;
      }

      if (!this.isPanning && !this.isDraggingJob && !this.isScalingJob && !this.isRotatingJob) {
        if (this.innerCutMode === 'select') {
          const [wx, wy] = this.screenToWorld(mx, my);
          const nextInner = this._hitTestInnerCut(wx, wy);
          const nextCand = nextInner >= 0 ? -1 : this._hitTestCandidate(wx, wy);
          if (nextInner !== this.hoveredInnerIdx || nextCand !== this.hoveredCandidateIdx) {
            this.hoveredInnerIdx = nextInner;
            this.hoveredCandidateIdx = nextCand;
            this.render();
          }
          this.canvas.style.cursor = (nextInner >= 0 || nextCand >= 0) ? 'pointer' : 'default';
          return;
        }
        if (this.innerCutDrawMode) {
          this.canvas.style.cursor = 'crosshair';
          return;
        }
        if (e.target === this.canvas && this.bounds?.isValid) {
          const hit = this._hitTestHandle(mx, my);
          if (hit) {
            this.canvas.style.cursor = hit.cursor;
          } else {
            const [wx, wy] = this.screenToWorld(mx, my);
            const inside = wx >= this.bounds.minX && wx <= this.bounds.maxX && wy >= this.bounds.minY && wy <= this.bounds.maxY;
            this.canvas.style.cursor = inside ? 'grab' : 'default';
          }
        }
        return;
      }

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
      } else if (this.isScalingJob && this.scaleState) {
        const [wx, wy] = this.screenToWorld(mx, my);
        const curDist = Math.hypot(wx - this.scaleState.anchorX, wy - this.scaleState.anchorY);
        this.scaleState.factor = Math.max(0.08, Math.min(20, curDist / this.scaleState.startDist));
        this.render();
      } else if (this.isRotatingJob && this.rotateState) {
        const [wx, wy] = this.screenToWorld(mx, my);
        const curAngle = Math.atan2(wy - this.rotateState.cy, wx - this.rotateState.cx) * 180 / Math.PI;
        let delta = curAngle - this.rotateState.startAngle;
        while (delta > 180) delta -= 360;
        while (delta <= -180) delta += 360;
        if (e.shiftKey) delta = Math.round(delta / 15) * 15;
        const rad = delta * Math.PI / 180;
        this.rotateState.deltaDeg = delta;
        this.rotateState.cos = Math.cos(rad);
        this.rotateState.sin = Math.sin(rad);
        this.render();
      }
    });

    window.addEventListener('mouseup', () => {
      if (this.innerCutDraft) {
        const d = this.innerCutDraft;
        this.innerCutDraft = null;
        const minX = Math.min(d.x1, d.x2);
        const maxX = Math.max(d.x1, d.x2);
        const minY = Math.min(d.y1, d.y2);
        const maxY = Math.max(d.y1, d.y2);
        const sw = Number(this.stampSizeMm?.w || 0);
        const sh = Number(this.stampSizeMm?.h || 0);
        if (maxX - minX >= 0.4 && maxY - minY >= 0.4 && this.onInnerCutDrawn) {
          this.onInnerCutDrawn({ shape: this.innerCutShape, minX, minY, maxX, maxY });
        } else if (sw >= 0.4 && sh >= 0.4 && this.onInnerCutDrawn) {
          this.onInnerCutDrawn({
            shape: this.innerCutShape,
            minX: d.x1 - sw * 0.5,
            maxX: d.x1 + sw * 0.5,
            minY: d.y1 - sh * 0.5,
            maxY: d.y1 + sh * 0.5
          });
        } else {
          this.render();
        }
        return;
      }
      if (this.isScalingJob && this.scaleState) {
        const { anchorX, anchorY, factor } = this.scaleState;
        this.isScalingJob = false;
        this.scaleState = null;
        this.canvas.style.cursor = 'default';
        if (Math.abs(factor - 1.0) > 0.005 && this.bounds?.isValid && this.onJobTransform) {
          const newW = this.bounds.width * factor;
          const x1 = anchorX + (this.bounds.minX - anchorX) * factor;
          const x2 = anchorX + (this.bounds.maxX - anchorX) * factor;
          const y1 = anchorY + (this.bounds.minY - anchorY) * factor;
          const y2 = anchorY + (this.bounds.maxY - anchorY) * factor;
          this.onJobTransform({
            targetWidthMm: newW,
            moveToX: Math.min(x1, x2),
            moveToY: Math.min(y1, y2),
            keepAspectRatio: true
          });
        } else {
          this.render();
        }
      }
      if (this.isRotatingJob && this.rotateState) {
        const { deltaDeg } = this.rotateState;
        this.isRotatingJob = false;
        this.rotateState = null;
        this.canvas.style.cursor = 'default';
        if (Math.abs(deltaDeg) > 0.3 && this.onJobTransform) {
          this.onJobTransform({ rotateDeg: deltaDeg });
        } else {
          this.render();
        }
      }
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

    // Active Keychain Jig slot overlay (visible even in Step 2 engraving!)
    if (this.showJigOverlay && this.activeJig && this.activeJigSlots.length > 0) {
      this._drawJigOverlay(ctx);
    }

    // Used Bed Area Highlight (drawn live under the job as it moves/scales/rotates)
    const isTransforming = this.isDraggingJob || this.isScalingJob || this.isRotatingJob;
    let areaInfo = null;
    if (this.bounds?.isValid) {
      const c1 = this._mapWorldPoint(this.bounds.minX, this.bounds.minY);
      const c2 = this._mapWorldPoint(this.bounds.maxX, this.bounds.minY);
      const c3 = this._mapWorldPoint(this.bounds.maxX, this.bounds.maxY);
      const c4 = this._mapWorldPoint(this.bounds.minX, this.bounds.maxY);
      const minX = Math.min(c1[0], c2[0], c3[0], c4[0]);
      const maxX = Math.max(c1[0], c2[0], c3[0], c4[0]);
      const minY = Math.min(c1[1], c2[1], c3[1], c4[1]);
      const maxY = Math.max(c1[1], c2[1], c3[1], c4[1]);
      const outOfBed = minX < -0.05 || minY < -0.05 || maxX > this.bedW + 0.05 || maxY > this.bedH + 0.05;
      const [xMin, yBot] = this.worldToScreen(minX, minY);
      const [xMax, yTop] = this.worldToScreen(maxX, maxY);
      areaInfo = { minX, maxX, minY, maxY, outOfBed, xMin, xMax, yTop, yBot };

      ctx.save();
      ctx.fillStyle = outOfBed
        ? 'rgba(239, 68, 68, 0.15)'
        : `rgba(16, 185, 129, ${isTransforming ? 0.14 : 0.08})`;
      if (this.cutPolygons.length > 0) {
        ctx.beginPath();
        for (const poly of this.cutPolygons) {
          if (poly.length < 3) continue;
          const p0w = this._mapWorldPoint(poly[0].x, poly[0].y);
          const [f0x, f0y] = this.worldToScreen(p0w[0], p0w[1]);
          ctx.moveTo(f0x, f0y);
          for (let i = 1; i < poly.length; i++) {
            const piw = this._mapWorldPoint(poly[i].x, poly[i].y);
            const [fx, fy] = this.worldToScreen(piw[0], piw[1]);
            ctx.lineTo(fx, fy);
          }
          ctx.closePath();
        }
        ctx.fill('evenodd');
      } else {
        ctx.fillRect(xMin, yTop, xMax - xMin, yBot - yTop);
      }
      ctx.restore();
    }

    for (let i = 0; i < this.segments.length; i++) {
      const s = this.segments[i];
      if (s.k === 0 && !this.showTravels) continue;
      if (i === 0 && s.k === 0 && Math.abs(s.x1) < 1e-6 && Math.abs(s.y1) < 1e-6) continue;

      const w1 = this._mapWorldPoint(s.x1, s.y1);
      const w2 = this._mapWorldPoint(s.x2, s.y2);
      const [sx1, sy1] = this.worldToScreen(w1[0], w1[1]);
      const [sx2, sy2] = this.worldToScreen(w2[0], w2[1]);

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

    // Candidate inner cutout overlays when user is in "Selecionar" mode
    if (this.innerCutMode === 'select' && this.innerCutCandidates.length > 0) {
      ctx.save();
      for (let ci = 0; ci < this.innerCutCandidates.length; ci++) {
        const cand = this.innerCutCandidates[ci];
        const poly = cand.points || [];
        if (poly.length < 3) continue;
        // Skip candidates already selected as active inner cuts
        const alreadySelected = this._hitTestInnerCut(cand.centerX, cand.centerY) >= 0;
        if (alreadySelected) continue;
        const hovered = ci === this.hoveredCandidateIdx;
        ctx.fillStyle = hovered ? 'rgba(56, 189, 248, 0.42)' : 'rgba(56, 189, 248, 0.22)';
        ctx.strokeStyle = hovered ? '#e0f2fe' : '#38bdf8';
        ctx.lineWidth = hovered ? 2.4 : 1.6;
        ctx.setLineDash([4, 3]);
        ctx.beginPath();
        const [p0x, p0y] = this.worldToScreen(poly[0].x, poly[0].y);
        ctx.moveTo(p0x, p0y);
        for (let i = 1; i < poly.length; i++) {
          const [px, py] = this.worldToScreen(poly[i].x, poly[i].y);
          ctx.lineTo(px, py);
        }
        ctx.closePath();
        ctx.fill();
        ctx.stroke();

        if (hovered) {
          const [cx, cy] = this.worldToScreen(cand.centerX, cand.centerY);
          const lbl = `+ Corte ${Number(cand.widthMm).toFixed(1)}×${Number(cand.heightMm).toFixed(1)} mm`;
          ctx.setLineDash([]);
          ctx.font = '600 10.5px Consolas, monospace';
          const tw = ctx.measureText(lbl).width + 10;
          ctx.fillStyle = 'rgba(15, 23, 42, 0.92)';
          ctx.fillRect(cx - tw * 0.5, cy - 22, tw, 17);
          ctx.fillStyle = '#bae6fd';
          ctx.fillText(lbl, cx - tw * 0.5 + 5, cy - 10);
        }
      }
      ctx.restore();
    }

    // CutAround Polygon(s) highlight (inner cuts in bright rose, outer contours in orange)
    if (this.cutPolygons.length > 0) {
      ctx.save();
      for (let pi = 0; pi < this.cutPolygons.length; pi++) {
        const poly = this.cutPolygons[pi];
        if (poly.length < 2) continue;
        const isInner = pi < this.cutInnerCount;
        const hoveredDel = isInner && this.innerCutMode === 'select' && pi === this.hoveredInnerIdx;
        ctx.setLineDash(isInner ? [4, 3] : [6, 4]);
        ctx.strokeStyle = hoveredDel ? '#ffe4e6' : (isInner ? '#fb7185' : '#fb923c');
        ctx.lineWidth = hoveredDel ? 3 : (isInner ? 2.2 : 2);
        ctx.beginPath();
        const p0w = this._mapWorldPoint(poly[0].x, poly[0].y);
        const [p0x, p0y] = this.worldToScreen(p0w[0], p0w[1]);
        ctx.moveTo(p0x, p0y);
        for (let i = 1; i < poly.length; i++) {
          const piw = this._mapWorldPoint(poly[i].x, poly[i].y);
          const [px, py] = this.worldToScreen(piw[0], piw[1]);
          ctx.lineTo(px, py);
        }
        ctx.closePath();
        if (hoveredDel) {
          ctx.fillStyle = 'rgba(244, 63, 94, 0.35)';
          ctx.fill();
        }
        ctx.stroke();
      }
      ctx.restore();
    }

    // Live draft preview while user draws an inner cutout on the canvas
    if (this.innerCutDraft) {
      const d = this.innerCutDraft;
      const minX = Math.min(d.x1, d.x2);
      const maxX = Math.max(d.x1, d.x2);
      const minY = Math.min(d.y1, d.y2);
      const maxY = Math.max(d.y1, d.y2);
      const [sx0, syBot] = this.worldToScreen(minX, minY);
      const [sx1, syTop] = this.worldToScreen(maxX, maxY);
      const rw = sx1 - sx0;
      const rh = syBot - syTop;
      ctx.save();
      ctx.fillStyle = 'rgba(244, 63, 94, 0.22)';
      ctx.strokeStyle = '#fb7185';
      ctx.lineWidth = 2;
      ctx.setLineDash([5, 3]);
      ctx.beginPath();
      if (this.innerCutShape === 1) {
        ctx.ellipse((sx0 + sx1) * 0.5, (syTop + syBot) * 0.5, Math.abs(rw) * 0.5, Math.abs(rh) * 0.5, 0, 0, Math.PI * 2);
      } else {
        ctx.rect(sx0, syTop, rw, rh);
      }
      ctx.fill();
      ctx.stroke();
      ctx.setLineDash([]);
      ctx.font = '600 10.5px Consolas, monospace';
      ctx.fillStyle = '#ffe4e6';
      ctx.fillText(`${(maxX - minX).toFixed(1)}×${(maxY - minY).toFixed(1)} mm`, sx0 + 4, syTop - 5);
      ctx.restore();
    }

    // Job Bounding Box, Interactive Scale/Rotate Handles & Live Used Bed Area Label
    if (areaInfo) {
      const { minX, maxX, minY, maxY, outOfBed, xMin, xMax, yTop, yBot } = areaInfo;
      const boxColor = outOfBed ? 'rgba(248, 113, 113, 0.95)' : 'rgba(52, 211, 153, 0.85)';

      ctx.save();
      ctx.setLineDash([4, 4]);
      ctx.strokeStyle = boxColor;
      ctx.lineWidth = 1.2;
      ctx.strokeRect(xMin, yTop, xMax - xMin, yBot - yTop);

      // Interactive handles (only drawn when idle/scaling so dragging stays crisp)
      if (!this.isRotatingJob) {
        const cxTop = (xMin + xMax) * 0.5;
        const rotY = yTop - 24;
        ctx.setLineDash([]);
        ctx.strokeStyle = boxColor;
        ctx.lineWidth = 1.5;
        ctx.beginPath();
        ctx.moveTo(cxTop, yTop);
        ctx.lineTo(cxTop, rotY);
        ctx.stroke();

        // Rotate knob
        ctx.fillStyle = '#0f172a';
        ctx.strokeStyle = '#38bdf8';
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(cxTop, rotY, 6.5, 0, Math.PI * 2);
        ctx.fill();
        ctx.stroke();

        // 4 proportional corner resize handles
        for (const [hx, hy] of [[xMin, yTop], [xMax, yTop], [xMin, yBot], [xMax, yBot]]) {
          ctx.fillStyle = '#0f172a';
          ctx.strokeStyle = boxColor;
          ctx.lineWidth = 2;
          ctx.beginPath();
          ctx.arc(hx, hy, 5.5, 0, Math.PI * 2);
          ctx.fill();
          ctx.stroke();
        }
      }

      // Live used bed area pill badge
      const wMm = maxX - minX;
      const hMm = maxY - minY;
      const rotText = this.isRotatingJob && this.rotateState
        ? ` • ↻ ${this.rotateState.deltaDeg >= 0 ? '+' : ''}${this.rotateState.deltaDeg.toFixed(1)}°`
        : '';
      const label = `${outOfBed ? '⚠ FORA DA MESA • ' : 'Área: '}${wMm.toFixed(1)}×${hMm.toFixed(1)} mm (${(wMm / 10).toFixed(1)}×${(hMm / 10).toFixed(1)} cm)${rotText}`;
      ctx.font = '600 11px Consolas, monospace';
      const padX = 7;
      const boxW = ctx.measureText(label).width + padX * 2;
      const boxH = 19;
      const pillX = Math.max(4, Math.min(w - boxW - 4, (xMin + xMax) * 0.5 - boxW * 0.5));
      const pillY = yTop > 56 ? yTop - boxH - 36 : yBot + 10;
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

  _drawJigOverlay(ctx) {
    const jig = this.activeJig;
    const clear = Number(jig.clearanceMm || 0);
    const shape = Number(jig.shape || 0);
    const holeD = Number(jig.holeDiameterMm || 0);
    const holeMargin = Number(jig.holeMarginMm || 3.5);
    const cornerR = Number(jig.cornerRadiusMm || 4) + clear * 0.5;

    ctx.save();
    for (const s of this.activeJigSlots) {
      const pw = s.width + clear;
      const ph = s.height + clear;
      const px = s.centerX - pw * 0.5;
      const py = s.centerY - ph * 0.5;
      const [sx0, syBot] = this.worldToScreen(px, py);
      const [sx1, syTop] = this.worldToScreen(px + pw, py + ph);
      const rw = sx1 - sx0;
      const rh = syBot - syTop;

      // Pocket outline
      ctx.strokeStyle = 'rgba(129, 140, 248, 0.72)';
      ctx.fillStyle = 'rgba(99, 102, 241, 0.06)';
      ctx.lineWidth = 1.4;
      ctx.setLineDash([5, 4]);
      ctx.beginPath();
      if (shape === 0) {
        ctx.ellipse((sx0 + sx1) * 0.5, (syTop + syBot) * 0.5, rw * 0.5, rh * 0.5, 0, 0, Math.PI * 2);
      } else if (shape === 4) {
        const cx = (sx0 + sx1) * 0.5;
        const cy = (syTop + syBot) * 0.5;
        const r = Math.min(rw, rh) * 0.5;
        for (let i = 0; i < 6; i++) {
          const a = (Math.PI / 3) * i - Math.PI / 6;
          const vx = cx + r * Math.cos(a);
          const vy = cy + r * Math.sin(a);
          if (i === 0) ctx.moveTo(vx, vy); else ctx.lineTo(vx, vy);
        }
        ctx.closePath();
      } else if (shape === 3 && ctx.roundRect) {
        ctx.roundRect(sx0, syTop, rw, rh, Math.min(cornerR * this.scale, rw * 0.4, rh * 0.4));
      } else {
        ctx.rect(sx0, syTop, rw, rh);
      }
      ctx.fill();
      ctx.stroke();

      // Safe engraving inner box
      const [ix0, iyBot] = this.worldToScreen(s.safeX, s.safeY);
      const [ix1, iyTop] = this.worldToScreen(s.safeX + s.safeWidth, s.safeY + s.safeHeight);
      ctx.strokeStyle = 'rgba(52, 211, 153, 0.35)';
      ctx.lineWidth = 1;
      ctx.setLineDash([2, 3]);
      ctx.strokeRect(ix0, iyTop, ix1 - ix0, iyBot - iyTop);

      // Keyring hole indicator
      if (holeD > 0.5) {
        const hy = s.y + s.height - holeMargin - holeD * 0.5;
        const [hx, hsy] = this.worldToScreen(s.centerX, hy);
        ctx.setLineDash([]);
        ctx.strokeStyle = 'rgba(251, 191, 36, 0.55)';
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.arc(hx, hsy, Math.max(2, holeD * 0.5 * this.scale), 0, Math.PI * 2);
        ctx.stroke();
      }

      // Slot index badge
      const badge = `#${s.index}`;
      ctx.setLineDash([]);
      ctx.font = '700 10.5px Consolas, monospace';
      const tw = ctx.measureText(badge).width + 6;
      const bx = sx0 + 3;
      const by = syBot - 15;
      ctx.fillStyle = 'rgba(15, 23, 42, 0.85)';
      ctx.fillRect(bx, by, tw, 13);
      ctx.fillStyle = '#a5b4fc';
      ctx.fillText(badge, bx + 3, by + 10);
    }
    ctx.restore();
  }
}
