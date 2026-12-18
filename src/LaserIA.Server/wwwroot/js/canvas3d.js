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
    this._buildLines();
    this.render();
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
      data.push(
        s.x1, s.y1, (s.z1 || 0) + zOff, r, g, b, a,
        s.x2, s.y2, (s.z2 || 0) + zOff, r, g, b, a
      );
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

    drawBuf(this.gridBuf, this.gridCount);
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
