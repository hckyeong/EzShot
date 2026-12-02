import type { DesktopApi } from "./api";

// 바이너리 프레임은 알파와 행 길이를 검사한 뒤 GPU에서 BGRA 채널을 바꿔 표시합니다.
export class VideoSurface {
  private gl: WebGLRenderingContext | null;
  private readonly fallback: CanvasRenderingContext2D | null;
  private texture: WebGLTexture | null = null;
  private vertices: WebGLBuffer | null = null;
  private program: WebGLProgram | null = null;

  // WebGL을 사용할 수 없을 때 동일한 원시 프레임을 2차원 캔버스로 표시합니다.
  constructor(private readonly canvas: HTMLCanvasElement) {
    this.gl = canvas.getContext("webgl", { alpha: false, antialias: false });
    this.fallback = this.gl ? null : canvas.getContext("2d", { alpha: false });
    if (this.gl) this.initialize(this.gl);
  }

  // 영상 사각형에 GPU 색 채널 교환 프로그램을 연결합니다.
  private initialize(gl: WebGLRenderingContext): void {
    const vertex = this.shader(gl, gl.VERTEX_SHADER, "attribute vec2 p; varying vec2 uv; void main(){ gl_Position=vec4(p,0.,1.); uv=vec2((p.x+1.)/2.,(1.-p.y)/2.); }");
    const fragment = this.shader(gl, gl.FRAGMENT_SHADER, "precision mediump float; varying vec2 uv; uniform sampler2D frame; void main(){ gl_FragColor=vec4(texture2D(frame,uv).bgr,1.); }");
    this.program = gl.createProgram();
    if (!this.program) throw new Error("영상 캔버스를 준비할 수 없습니다.");
    gl.attachShader(this.program, vertex); gl.attachShader(this.program, fragment);
    gl.linkProgram(this.program);
    gl.deleteShader(vertex); gl.deleteShader(fragment);
    if (!gl.getProgramParameter(this.program, gl.LINK_STATUS)) throw new Error("영상 색상 프로그램을 연결할 수 없습니다.");
    gl.useProgram(this.program);
    this.vertices = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, this.vertices);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    const position = gl.getAttribLocation(this.program, "p");
    gl.enableVertexAttribArray(position);
    gl.vertexAttribPointer(position, 2, gl.FLOAT, false, 0, 0);
    this.texture = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, this.texture);
    for (const property of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, property, gl.CLAMP_TO_EDGE);
    for (const property of [gl.TEXTURE_MIN_FILTER, gl.TEXTURE_MAG_FILTER]) gl.texParameteri(gl.TEXTURE_2D, property, gl.LINEAR);
  }

  // 준비 오류를 화면에 표시할 수 있도록 셰이더 결과를 검증합니다.
  private shader(gl: WebGLRenderingContext, type: number, source: string): WebGLShader {
    const shader = gl.createShader(type);
    if (!shader) throw new Error("영상 색상 셰이더를 준비할 수 없습니다.");
    gl.shaderSource(shader, source); gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) { gl.deleteShader(shader); throw new Error("영상 색상 셰이더를 컴파일할 수 없습니다."); }
    return shader;
  }

  // 현재 화면에 제출된 시각만 반환해 안내선을 같은 프레임에 맞춥니다.
  draw(bytes: ArrayBuffer): number | null {
    if (!bytes.byteLength) { this.clear(); return null; }
    if (bytes.byteLength < 24) throw new Error("미리보기 응답 헤더가 잘렸습니다.");
    const header = new DataView(bytes);
    const w = header.getInt32(0, true), h = header.getInt32(4, true);
    const stride = header.getInt32(8, true), length = header.getInt32(12, true);
    if (w < 1 || h < 1 || stride !== w * 4 || length !== h * stride || length !== bytes.byteLength - 24)
      throw new Error("미리보기 프레임 크기가 응답과 일치하지 않습니다.");
    const bgra = new Uint8Array(bytes, 24, length);
    if (this.canvas.width !== w || this.canvas.height !== h) { this.canvas.width = w; this.canvas.height = h; }
    if (this.gl) {
      const gl = this.gl;
      gl.viewport(0, 0, w, h);
      gl.bindTexture(gl.TEXTURE_2D, this.texture);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, bgra);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    } else if (this.fallback) {
      const image = this.fallback.createImageData(w, h);
      for (let i = 0; i < bgra.length; i += 4) {
        image.data[i] = bgra[i + 2]; image.data[i + 1] = bgra[i + 1];
        image.data[i + 2] = bgra[i]; image.data[i + 3] = 255;
      }
      this.fallback.putImageData(image, 0, 0);
    }
    return Number(header.getBigInt64(16, true)) / 10_000_000;
  }

  // 새 작업이 비어 있을 때 이전 작업의 프레임을 지웁니다.
  clear(): void {
    if (this.gl) { this.gl.clearColor(0, 0, 0, 1); this.gl.clear(this.gl.COLOR_BUFFER_BIT); }
    else this.fallback?.clearRect(0, 0, this.canvas.width, this.canvas.height);
  }

  // 창이 닫힐 때 그래픽 자원을 반환합니다.
  dispose(): void {
    if (!this.gl) return;
    this.gl.deleteTexture(this.texture);
    this.gl.deleteBuffer(this.vertices);
    this.gl.deleteProgram(this.program);
    this.gl = null;
  }
}

// 화면 표시와 같은 시작 시각에 Rust 혼합 PCM을 예약합니다.
export class VideoAudio {
  private context: AudioContext | null = null;
  private nodes = new Set<AudioBufferSourceNode>();
  private generation = 0;
  private timer = 0;
  private pendingGeneration: number | undefined;
  private next = 0;
  private epoch = 0;
  private start = 0;
  private clockReady = false;

  // 재생 스케줄과 바이너리 읽기를 분리합니다.
  constructor(private readonly api: DesktopApi) {}

  // 현재 재생 위치부터 오디오를 예약하고 오디오 시계 기준점을 반환합니다.
  async play(position: number): Promise<void> {
    this.stop();
    this.context ??= new AudioContext();
    const generation = this.generation;
    await this.context.resume();
    if (generation !== this.generation) return;
    this.next = position;
    this.start = position;
    this.epoch = 0;
    const ready = await this.api.call<{ ready: boolean }>("video.prepareAudio");
    if (!ready.ready || generation !== this.generation) return;
    this.epoch = 0;
    await this.fill(generation);
    if (generation === this.generation) this.timer = window.setInterval(() => {
      void this.fill(generation).catch(() => this.stop());
    }, 170);
  }

  // 과도한 네이티브 왕복을 막고 반 초 분량의 제한된 PCM을 교대로 예약합니다.
  private async fill(generation: number): Promise<void> {
    const context = this.context;
    if (!context || this.pendingGeneration === generation || generation !== this.generation || (this.clockReady && this.epoch + this.next - this.start - context.currentTime > 0.7)) return;
    this.pendingGeneration = generation;
    try {
      const bytes = await this.api.bytes("video.audio", { at: this.next, frames: 24000 });
      if (generation !== this.generation || !bytes.byteLength) return;
      if (bytes.byteLength < 24) throw new Error("오디오 응답이 잘렸습니다.");
      const header = new DataView(bytes);
      const rate = header.getUint32(0, true), channels = header.getUint32(4, true), frames = header.getUint32(8, true);
      const first = Number(header.getBigInt64(16, true)) / rate;
      if (!frames) { window.clearInterval(this.timer); return; }
      if (!rate || channels < 1 || channels > 8 || bytes.byteLength !== 24 + frames * channels * 4)
        throw new Error("오디오 프레임 크기가 유효하지 않습니다.");
      const pcm = new Float32Array(bytes, 24);
      const narrow = context.createBuffer(channels, frames, rate);
      for (let ch = 0; ch < channels; ch++) {
        const output = narrow.getChannelData(ch);
        for (let frame = 0; frame < frames; frame++) output[frame] = pcm[frame * channels + ch];
      }
      const source = context.createBufferSource();
      this.nodes.add(source); source.onended = () => this.nodes.delete(source);
      source.buffer = narrow; source.connect(context.destination);
      if (!this.clockReady) { this.epoch = context.currentTime + 0.04; this.clockReady = true; }
      const target = this.epoch + first - this.start;
      const skip = Math.max(0, context.currentTime - target);
      if (skip < frames / rate) source.start(Math.max(target, context.currentTime), skip);
      else { this.nodes.delete(source); source.disconnect(); }
      this.next = first + frames / rate;
    } finally { if (this.pendingGeneration === generation) this.pendingGeneration = undefined; }
  }

  // 첫 PCM이 예약된 클럭을 영상 프레임의 시간 좌표로 반환합니다.
  position(): number | undefined {
    return this.context && this.clockReady ? this.start + Math.max(0, this.context.currentTime - this.epoch) : undefined;
  }

  // 탐색하거나 창을 닫으면 기존 오디오 예약을 곧바로 무효화합니다.
  stop(): void {
    this.generation++;
    this.clockReady = false;
    window.clearInterval(this.timer);
    for (const item of this.nodes) { item.stop(); item.disconnect(); }
    this.nodes.clear();
  }

  // 오디오 컨텍스트의 시스템 장치를 반환합니다.
  dispose(): void { this.stop(); void this.context?.close(); this.context = null; }
}
