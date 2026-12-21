export class Canvas3DRenderer {
  constructor(canvas) {
    this.canvas = canvas;
    this.gl = canvas.getContext('webgl', { antialias: true });
    this.bedW = 400;
    this.bedH = 400;
    this.segments = [];
    this.laserPos = { x: 0, y: 0, z: 0 };

    this.yaw = -0.65;
    this.pitch = 0.85;
    this.distance = 520;
    this.target = [200, 200, 0];
    this.dragging = false;
    this.lastMouse = { x: 0, y: 0 };

    this.program = null;
    this.lineBuf = null;
    this.lineCount = 0;
    this.gridBuf = null;
    this.gridCount = 0;
    this.rotaryBuf = null;
    this.rotaryCount = 0;
    this.rotaryConfig = {
      enabled: false,
      diameterLargeMm: 75,
      diameterSmallMm: 75,
      lengthMm: 120,
      handleAngleDeg: 0,
      overlapMm: 0.15
    };

    if (this.gl) {
      this._initGl();
      this._buildGrid();
      this._bindEvents();
    }
  }

  _initGl() {
    const gl = this.gl;
    const vs = `
      attribute vec3 aPos;
      attribute vec4 aColor;
      uniform mat4 uMvp;
      varying vec4 vColor;
      void main() {
        gl_Position = uMvp * vec4(aPos, 1.0);
        vColor = aColor;
      }`;
    const fs = `
      precision mediump float;
      varying vec4 vColor;
      void main() {
        gl_FragColor = vColor;
      }`;

    const compile = (type, src) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, src);
      gl.compileShader(s);
      return s;
    };

    const prog = gl.createProgram();
    gl.attachShader(prog, compile(gl.VERTEX_SHADER, vs));
    gl.attachShader(prog, compile(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(prog);
    this.program = prog;
    this.aPos = gl.getAttribLocation(prog, 'aPos');
    this.aColor = gl.getAttribLocation(prog, 'aColor');
    this.uMvp = gl.getUniformLocation(prog, 'uMvp');
    this.lineBuf = gl.createBuffer();
    this.gridBuf = gl.createBuffer();
    this.rotaryBuf = gl.createBuffer();

    gl.enable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
  }

  _bindEvents() {
    window.addEventListener('resize', () => this.render());
    this.canvas.addEventListener('mousedown', (e) => {
      this.dragging = true;
      this.lastMouse = { x: e.clientX, y: e.clientY };
    });
    window.addEventListener('mousemove', (e) => {
      if (!this.dragging) return;
      const dx = e.clientX - this.lastMouse.x;
      const dy = e.clientY - this.lastMouse.y;
      this.lastMouse = { x: e.clientX, y: e.clientY };
      if (e.shiftKey) {
        this.target[0] -= dx * 0.6;
        this.target[1] += dy * 0.6;
      } else {
        this.yaw += dx * 0.008;
        this.pitch = Math.max(0.15, Math.min(1.52, this.pitch + dy * 0.008));
      }
      this.render();
    });
    window.addEventListener('mouseup', () => { this.dragging = false; });
    this.canvas.addEventListener('wheel', (e) => {
      e.preventDefault();
      this.distance = Math.max(60, Math.min(2200, this.distance * (e.deltaY > 0 ? 1.1 : 0.9)));
      this.render();
    }, { passive: false });
  }

  setWorkspace(state) {
    this.bedW = state.bedWidthMm || 400;
    this.bedH = state.bedHeightMm || 400;
    this.target = [this.bedW * 0.5, this.bedH * 0.5, 0];
    this.segments = state.segments || [];
    this._buildGrid();
    this._buildRotaryMesh();
    this._buildLines();
    this.render();
  }

  setRotaryPreview(config) {
    this.rotaryConfig = { ...this.rotaryConfig, ...(config || {}) };
    if (this.rotaryConfig.enabled) {
      const len = this.rotaryConfig.lengthMm || 120;
      const rMax = Math.max(this.rotaryConfig.diameterLargeMm || 75, this.rotaryConfig.diameterSmallMm || 75) * 0.5;
      this.target = [len * 0.5, 0, 0];
      this.distance = Math.max(180, len * 2.1 + rMax * 2.0);
    } else {
      this.target = [this.bedW * 0.5, this.bedH * 0.5, 0];
    }
    this._buildRotaryMesh();
    this._buildLines();
    this.render();
  }

  _buildRotaryMesh() {
    if (!this.gl || !this.rotaryBuf) return;
    if (!this.rotaryConfig.enabled) {
      this.rotaryCount = 0;
      return;
    }

    const cfg = this.rotaryConfig;
    const len = Math.max(10, cfg.lengthMm || 120);
    const r1 = Math.max(2.5, (cfg.diameterLargeMm || 75) * 0.5);
    const r2 = Math.max(2.5, (cfg.diameterSmallMm || 75) * 0.5);
    const segs = 48;
    const rings = 9;
    const data = [];
    const pushLine = (x1, y1, z1, x2, y2, z2, r, g, b, a) => {
      data.push(x1, y1, z1, r, g, b, a, x2, y2, z2, r, g, b, a);
    };

    const rAt = (x) => r1 + (r2 - r1) * Math.max(0, Math.min(1, x / len));
    // Circumferential rings
    for (let ri = 0; ri < rings; ri++) {
      const x = (ri / (rings - 1)) * len;
      const rad = rAt(x);
      for (let i = 0; i < segs; i++) {
        const a0 = (i / segs) * Math.PI * 2;
        const a1 = ((i + 1) / segs) * Math.PI * 2;
        pushLine(x, rad * Math.sin(a0), rad * Math.cos(a0), x, rad * Math.sin(a1), rad * Math.cos(a1), 0.25, 0.55, 0.85, 0.35);
      }
    }
    // Longitudinal ribs
    for (let i = 0; i < 12; i++) {
      const ang = (i / 12) * Math.PI * 2;
      pushLine(0, r1 * Math.sin(ang), r1 * Math.cos(ang), len, r2 * Math.sin(ang), r2 * Math.cos(ang), 0.25, 0.55, 0.85, 0.22);
    }

    // Centerline laser reference (top of cylinder, Z+)
    pushLine(0, 0, r1 + 0.5, len, 0, r2 + 0.5, 0.1, 0.95, 0.55, 0.9);

    // Handle / original logo visual reference marker at handleAngleDeg
    const hAng = ((cfg.handleAngleDeg || 0) * Math.PI) / 180;
    const hr1 = r1 + 14;
    const hr2 = r2 + 14;
    const hx0 = len * 0.22, hx1 = len * 0.78;
    const baseR0 = rAt(hx0), baseR1 = rAt(hx1);
    const s = Math.sin(hAng), c = Math.cos(hAng);
    pushLine(hx0, baseR0 * s, baseR0 * c, hx0, hr1 * s, hr1 * c, 1.0, 0.58, 0.12, 1.0);
    pushLine(hx1, baseR1 * s, baseR1 * c, hx1, hr2 * s, hr2 * c, 1.0, 0.58, 0.12, 1.0);
    pushLine(hx0, hr1 * s, hr1 * c, hx1, hr2 * s, hr2 * c, 1.0, 0.58, 0.12, 1.0);

    const arr = new Float32Array(data);
    this.gl.bindBuffer(this.gl.ARRAY_BUFFER, this.rotaryBuf);
    this.gl.bufferData(this.gl.ARRAY_BUFFER, arr, this.gl.STATIC_DRAW);
    this.rotaryCount = arr.length / 7;
  }

  setLaserPosition(x, y, z) {
    this.laserPos = { x, y, z };
    this.render();
  }

  _buildGrid() {
    if (!this.gl) return;
    const data = [];
    const pushLine = (x1, y1, z1, x2, y2, z2, r, g, b, a) => {
      data.push(x1, y1, z1, r, g, b, a, x2, y2, z2, r, g, b, a);
    };

    for (let x = 0; x <= this.bedW; x += 25) {
      const maj = x % 100 === 0;
      pushLine(x, 0, 0, x, this.bedH, 0, 0.4, 0.5, 0.65, maj ? 0.35 : 0.14);
    }
    for (let y = 0; y <= this.bedH; y += 25) {
      const maj = y % 100 === 0;
      pushLine(0, y, 0, this.bedW, y, 0, 0.4, 0.5, 0.65, maj ? 0.35 : 0.14);
    }
    // Axes
    pushLine(0, 0, 0.2, 50, 0, 0.2, 1, 0.25, 0.25, 1);
    pushLine(0, 0, 0.2, 0, 50, 0.2, 0.2, 0.9, 0.5, 1);
    pushLine(0, 0, 0, 0, 0, 35, 0.3, 0.6, 1, 1);

    const arr = new Float32Array(data);
    this.gl.bindBuffer(this.gl.ARRAY_BUFFER, this.gridBuf);
    this.gl.bufferData(this.gl.ARRAY_BUFFER, arr, this.gl.STATIC_DRAW);
    this.gridCount = arr.length / 7;
  }

  _buildLines() {
    if (!this.gl) return;
    const data = [];
    const rot = this.rotaryConfig && this.rotaryConfig.enabled;
    const len = Math.max(10, (this.rotaryConfig && this.rotaryConfig.lengthMm) || 120);
    const r1 = Math.max(2.5, ((this.rotaryConfig && this.rotaryConfig.diameterLargeMm) || 75) * 0.5);
    const r2 = Math.max(2.5, ((this.rotaryConfig && this.rotaryConfig.diameterSmallMm) || 75) * 0.5);
    const rAt = (x) => r1 + (r2 - r1) * Math.max(0, Math.min(1, x / len));
    let minX = 0, maxX = len, minY = 0, maxY = 100;
    if (rot && this.segments.length > 0) {
      minX = Infinity; maxX = -Infinity; minY = Infinity; maxY = -Infinity;
      for (let i = 0; i < this.segments.length; i++) {
        const s = this.segments[i];
        if (s.x1 < minX) minX = s.x1; if (s.x1 > maxX) maxX = s.x1;
        if (s.y1 < minY) minY = s.y1; if (s.y1 > maxY) maxY = s.y1;
      }
    }
    const midX = (minX + maxX) * 0.5;
    const midY = (minY + maxY) * 0.5;
    const mapPt = (x, y, z, zOff) => {
      if (!rot) return [x, y, z + zOff];
      const lx = len * 0.5 + (x - midX);
      const rad = rAt(lx) + 0.6;
      const theta = (y - midY) / Math.max(2.5, rad);
      return [lx, rad * Math.sin(theta), rad * Math.cos(theta)];
    };

    for (let i = 0; i < this.segments.length; i++) {
      const s = this.segments[i];
      let r = 0.22, g = 0.74, b = 0.97, a = 0.9;
      let zOff = 0.3;
      if (s.k === 0) {
        r = 0.22; g = 0.74; b = 0.97; a = 0.22; zOff = 4.0; // G0 elevated slightly in 3D!
      } else if (s.k === 2) {
        r = 0.98; g = 0.45; b = 0.09; a = 0.98; zOff = 0.5;
      } else {
        const p = s.p || 0.7;
        r = 0.2 + p * 0.8;
        g = 0.75 - p * 0.4;
        b = 0.95 - p * 0.7;
        a = 0.45 + p * 0.55;
      }
      const p1 = mapPt(s.x1, s.y1, s.z1 || 0, zOff);
      const p2 = mapPt(s.x2, s.y2, s.z2 || 0, zOff);
      data.push(p1[0], p1[1], p1[2], r, g, b, a, p2[0], p2[1], p2[2], r, g, b, a);
    }

    const arr = new Float32Array(data);
    this.gl.bindBuffer(this.gl.ARRAY_BUFFER, this.lineBuf);
    this.gl.bufferData(this.gl.ARRAY_BUFFER, arr, this.gl.STATIC_DRAW);
    this.lineCount = arr.length / 7;
  }

  render() {
    if (!this.gl || this.canvas.classList.contains('hidden')) return;
    const gl = this.gl;
    const dpr = window.devicePixelRatio || 1;
    const rect = this.canvas.getBoundingClientRect();
    const w = Math.max(100, Math.floor(rect.width * dpr));
    const h = Math.max(100, Math.floor(rect.height * dpr));
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w; this.canvas.height = h;
    }

    gl.viewport(0, 0, w, h);
    gl.clearColor(0.03, 0.05, 0.09, 1);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.useProgram(this.program);

    const cx = this.target[0] + this.distance * Math.cos(this.pitch) * Math.sin(this.yaw);
    const cy = this.target[1] - this.distance * Math.cos(this.pitch) * Math.cos(this.yaw);
    const cz = this.target[2] + this.distance * Math.sin(this.pitch);

    const proj = perspective(45 * Math.PI / 180, w / h, 1, 5000);
    const view = lookAt([cx, cy, cz], this.target, [0, 0, 1]);
    const mvp = mulMat4(proj, view);
    gl.uniformMatrix4fv(this.uMvp, false, mvp);

    const drawBuf = (buf, count) => {
      if (count <= 0) return;
      gl.bindBuffer(gl.ARRAY_BUFFER, buf);
      gl.enableVertexAttribArray(this.aPos);
      gl.vertexAttribPointer(this.aPos, 3, gl.FLOAT, false, 28, 0);
      gl.enableVertexAttribArray(this.aColor);
      gl.vertexAttribPointer(this.aColor, 4, gl.FLOAT, false, 28, 12);
      gl.drawArrays(gl.LINES, 0, count);
    };

    if (this.rotaryConfig && this.rotaryConfig.enabled) {
      drawBuf(this.rotaryBuf, this.rotaryCount);
    } else {
      drawBuf(this.gridBuf, this.gridCount);
    }
    drawBuf(this.lineBuf, this.lineCount);
  }
}

function perspective(fov, aspect, near, far) {
  const f = 1 / Math.tan(fov / 2), nf = 1 / (near - far);
  return new Float32Array([
    f / aspect, 0, 0, 0,
    0, f, 0, 0,
    0, 0, (far + near) * nf, -1,
    0, 0, 2 * far * near * nf, 0
  ]);
}

function lookAt(eye, center, up) {
  let zx = eye[0] - center[0], zy = eye[1] - center[1], zz = eye[2] - center[2];
  let len = Math.hypot(zx, zy, zz) || 1; zx /= len; zy /= len; zz /= len;
  let xx = up[1] * zz - up[2] * zy, xy = up[2] * zx - up[0] * zz, xz = up[0] * zy - up[1] * zx;
  len = Math.hypot(xx, xy, xz) || 1; xx /= len; xy /= len; xz /= len;
  const yx = zy * xz - zz * xy, yy = zz * xx - zx * xz, yz = zx * xy - zy * xx;
  return new Float32Array([
    xx, yx, zx, 0,
    xy, yy, zy, 0,
    xz, yz, zz, 0,
    -(xx * eye[0] + xy * eye[1] + xz * eye[2]),
    -(yx * eye[0] + yy * eye[1] + yz * eye[2]),
    -(zx * eye[0] + zy * eye[1] + zz * eye[2]),
    1
  ]);
}

function mulMat4(a, b) {
  const out = new Float32Array(16);
  for (let c = 0; c < 4; c++) {
    for (let r = 0; r < 4; r++) {
      out[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3];
    }
  }
  return out;
}
