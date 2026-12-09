/**
 * 教师绑定码专用二维码：固定 Version 4-L、字节模式和掩码 0。
 * 64 位十六进制码占 64 字节，容量足够；不接受任意文本或外部图片地址。
 * 一个纠错块：80 个数据码字 + 20 个 Reed–Solomon 纠错码字。
 */
export function bindCodeQrSvg(token: string): string {
  if (!/^[a-f0-9]{64}$/i.test(token)) throw new Error('绑定码格式不正确');
  const bits: number[] = [];
  const append = (value: number, length: number) => {
    for (let i = length - 1; i >= 0; i--) bits.push((value >>> i) & 1);
  };
  append(4, 4);
  append(token.length, 8);
  for (const character of token) append(character.charCodeAt(0), 8);
  append(0, 4);
  while (bits.length % 8) bits.push(0);
  const data: number[] = [];
  for (let i = 0; i < bits.length; i += 8) {
    data.push(bits.slice(i, i + 8).reduce((value, bit) => (value << 1) | bit, 0));
  }
  let pad = 0;
  while (data.length < 80) data.push(pad++ % 2 === 0 ? 0xec : 0x11);

  const multiply = (a: number, b: number) => {
    let product = 0;
    while (b) {
      if (b & 1) product ^= a;
      b >>>= 1;
      a <<= 1;
      if (a & 0x100) a ^= 0x11d;
    }
    return product;
  };
  const divisor = new Array<number>(20).fill(0);
  divisor[19] = 1;
  let root = 1;
  for (let i = 0; i < 20; i++) {
    for (let j = 0; j < 20; j++) {
      divisor[j] = multiply(divisor[j], root) ^ (j + 1 < 20 ? divisor[j + 1] : 0);
    }
    root = multiply(root, 2);
  }
  const remainder = new Array<number>(20).fill(0);
  for (const byte of data) {
    const factor = byte ^ remainder.shift()!;
    remainder.push(0);
    for (let i = 0; i < 20; i++) remainder[i] ^= multiply(divisor[i], factor);
  }
  const codewords = [...data, ...remainder];
  const size = 33;
  const modules = Array.from({length: size}, () => new Array<boolean>(size).fill(false));
  const reserved = Array.from({length: size}, () => new Array<boolean>(size).fill(false));
  const set = (x: number, y: number, dark: boolean) => {
    if (x < 0 || y < 0 || x >= size || y >= size) return;
    modules[y][x] = dark;
    reserved[y][x] = true;
  };
  for (let i = 0; i < size; i++) {
    set(6, i, i % 2 === 0);
    set(i, 6, i % 2 === 0);
  }
  for (const [cx, cy] of [[3, 3], [29, 3], [3, 29]]) {
    for (let dy = -4; dy <= 4; dy++) {
      for (let dx = -4; dx <= 4; dx++) {
        const distance = Math.max(Math.abs(dx), Math.abs(dy));
        set(cx + dx, cy + dy, distance !== 2 && distance !== 4);
      }
    }
  }
  for (let dy = -2; dy <= 2; dy++) {
    for (let dx = -2; dx <= 2; dx++) set(26 + dx, 26 + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1);
  }
  const formatData = 8; // L 级纠错的格式位为 01，掩码编号为 000。
  let formatRemainder = formatData;
  for (let i = 0; i < 10; i++) formatRemainder = (formatRemainder << 1) ^ ((formatRemainder >>> 9) * 0x537);
  const format = ((formatData << 10) | formatRemainder) ^ 0x5412;
  const formatBit = (i: number) => ((format >>> i) & 1) !== 0;
  for (let i = 0; i <= 5; i++) set(8, i, formatBit(i));
  set(8, 7, formatBit(6));
  set(8, 8, formatBit(7));
  set(7, 8, formatBit(8));
  for (let i = 9; i < 15; i++) set(14 - i, 8, formatBit(i));
  for (let i = 0; i < 8; i++) set(size - 1 - i, 8, formatBit(i));
  for (let i = 8; i < 15; i++) set(8, size - 15 + i, formatBit(i));
  set(8, size - 8, true);

  let bitIndex = 0;
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5;
    const upward = ((right + 1) & 2) === 0;
    for (let vertical = 0; vertical < size; vertical++) {
      const y = upward ? size - 1 - vertical : vertical;
      for (let j = 0; j < 2; j++) {
        const x = right - j;
        if (reserved[y][x]) continue;
        const dark = bitIndex < 800 && ((codewords[bitIndex >>> 3] >>> (7 - (bitIndex & 7))) & 1) !== 0;
        modules[y][x] = dark !== ((x + y) % 2 === 0);
        bitIndex++;
      }
    }
  }
  const paths: string[] = [];
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) if (modules[y][x]) paths.push(`M${x + 4},${y + 4}h1v1h-1z`);
  }
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 41 41" shape-rendering="crispEdges"><rect width="41" height="41" fill="white"/><path d="${paths.join('')}" fill="#111"/></svg>`;
}
