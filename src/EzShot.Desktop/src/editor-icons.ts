// 두 편집 창이 함께 쓰는 20×20 선 아이콘입니다.
const shapes = {
  select: "<path d='M5 3.2l10.4 7-4.7 1.1-2.4 4.4z'/>",
  marquee: "<rect x='3.5' y='3.5' width='13' height='13' rx='1' stroke-dasharray='2.8 2.2'/>",
  lasso: "<path d='M10 3.8c4 0 7 1.9 7 4.6S14 13 10 13s-7-1.9-7-4.6 3-4.6 7-4.6zM6.4 12.6c-1.7.7-1.8 2.8-.1 3.3 1 .3 1.8-.2 1.9-1'/>",
  pen: "<path d='M4 16l.9-3.8L13.4 3.7a1.4 1.4 0 012 0l.9.9a1.4 1.4 0 010 2L7.8 15.1zM12 5.1l2.9 2.9'/>",
  rectangle: "<rect x='3.3' y='4.5' width='13.4' height='11' rx='1'/>",
  ellipse: "<ellipse cx='10' cy='10' rx='7' ry='5.8'/>",
  line: "<path d='M4 16L16 4'/>",
  arrow: "<path d='M4 16L15.6 4.4M8.6 4h7.4v7.4'/>",
  text: "<path d='M4.5 6.2V4h11v2.2M10 4v12M7.6 16h4.8'/>",
  balloon: "<path d='M3.5 4h13v9.2H9.4L6 16.6v-3.4H3.5z'/>",
  image: "<rect x='3' y='4' width='14' height='12' rx='1.2'/><circle cx='7.2' cy='8' r='1.3'/><path d='M3.4 14.6l4.2-3.8 2.9 2.4 2.8-2.8 3.4 3.2'/>",
  emoji: "<circle cx='10' cy='10' r='7'/><path d='M6.9 11.6c.7 1.5 1.8 2.2 3.1 2.2s2.4-.7 3.1-2.2M7.6 7.6v.7M12.4 7.6v.7'/>",
  cursor: "<path d='M6 3v12.2l3-2.7 1.9 4.2 1.9-.9-1.9-4.1 4-.2z'/>",
  step: "<circle cx='10' cy='10' r='7'/><path d='M8.7 7.9l1.8-1.4v7'/>",
  highlight: "<path d='M4 16.5h12M6 12.4l6.2-8.2 3.4 2.6-6.2 8.2-3.4.2z'/>",
  magnify: "<circle cx='8.8' cy='8.8' r='5.2'/><path d='M12.7 12.7L17 17M8.8 6.8v4M6.8 8.8h4'/>",
  spotlight: "<circle cx='10' cy='10' r='3'/><path d='M10 2.8v2M10 15.2v2M2.8 10h2M15.2 10h2M4.9 4.9l1.4 1.4M13.7 13.7l1.4 1.4M15.1 4.9l-1.4 1.4M6.3 13.7l-1.4 1.4'/>",
  mosaic: "<rect x='3.5' y='3.5' width='13' height='13' rx='1'/><path class='eu-fill' d='M3.5 3.5h4.4v4.4H3.5zM7.9 7.9h4.3v4.3H7.9zM12.2 3.5h4.3v4.4h-4.3zM3.5 12.2h4.4v4.3H3.5zM12.2 12.2h4.3v4.3h-4.3z'/>",
  blur: "<path d='M10 3c2.9 3.3 4.7 5.9 4.7 8.3a4.7 4.7 0 01-9.4 0C5.3 8.9 7.1 6.3 10 3z'/><path d='M12.2 11.5a2.3 2.3 0 01-2.2 2.3'/>",
  eraser: "<path d='M8.3 15.7l-4.5-4.5a1.1 1.1 0 010-1.6l5.9-5.9a1.1 1.1 0 011.6 0l4.9 4.9a1.1 1.1 0 010 1.6l-5.5 5.5zM6.7 6.7l6.5 6.5M8.3 15.7H17'/>",
  smartEraser: "<path d='M7.6 16.3l-3.7-3.7a1 1 0 010-1.5l4.6-4.6a1 1 0 011.5 0l3.8 3.8a1 1 0 010 1.5l-4.5 4.5zM7.6 16.3H16M14.8 2.8v3.4M13.1 4.5h3.4'/>",
  crop: "<path d='M6 2.7V14h11.3M2.7 6H14v11.3'/>",
  cutOut: "<path d='M3.5 3.5h13v3.8h-13zM3.5 12.7h13v3.8h-13zM3 10h1.6M7 10h1.6M11.3 10h1.6M15.3 10h1.6'/>",
  rotate: "<path d='M15.9 10.3a5.9 5.9 0 11-1.9-4.6M14.4 2.6v3.3h-3.3'/>",
  flip: "<path d='M10 3v14M7.4 5.5L3 14.5h4.4zM12.6 5.5l4.4 9h-4.4z'/>",
  resize: "<path d='M11.5 3.8h4.7v4.7M8.5 16.2H3.8v-4.7M16 4l-4.8 4.8M4 16l4.8-4.8'/>",
  canvas: "<rect x='6.4' y='6.4' width='7.2' height='7.2'/><path d='M3 6.2V3h3.2M13.8 3H17v3.2M17 13.8V17h-3.2M6.2 17H3v-3.2'/>",
  autoCrop: "<path d='M6 4v10h10M4 6h10v10' stroke-dasharray='2.6 1.9'/>",
  effects: "<path d='M3.8 16.2l8.4-8.4M10.5 6.1l3.4 3.4M14.5 2.8v3.4M12.8 4.5h3.4M16.6 9.8v2.4M15.4 11h2.4M7.5 3.2v2.4M6.3 4.4h2.4'/>",
  background: "<rect x='3.5' y='3.5' width='13' height='13' rx='2'/><path d='M3.8 12.5l8.7-8.7M7.5 16.2l8.7-8.7'/>",
  bucket: "<path d='M9.3 3.6l5.9 5.9-5.4 5.4a1.4 1.4 0 01-2 0l-3.9-3.9a1.4 1.4 0 010-2zM3.8 10h11M16.7 12.4c.9 1.2 1.3 1.9 1.3 2.5a1.3 1.3 0 01-2.6 0c0-.6.4-1.3 1.3-2.5z'/>",
  padding: "<rect x='3' y='3' width='14' height='14' rx='1'/><rect x='7' y='7' width='6' height='6'/>",
  corners: "<path d='M4 16V9.5A5.5 5.5 0 019.5 4H16'/>",
  shadow: "<rect x='3.5' y='3.5' width='10' height='10' rx='1.5'/><path d='M6.5 16.5H15a1.5 1.5 0 001.5-1.5V6.5'/>",
  undo: "<path d='M7.2 4L3.7 7.5 7.2 11M3.7 7.5h7.9a4.3 4.3 0 010 8.6H8'/>",
  redo: "<path d='M12.8 4l3.5 3.5-3.5 3.5M16.3 7.5H8.4a4.3 4.3 0 000 8.6H12'/>",
  copy: "<rect x='7' y='7' width='9.5' height='9.5' rx='1.5'/><path d='M13 7V5a1.5 1.5 0 00-1.5-1.5H5A1.5 1.5 0 003.5 5v6.5A1.5 1.5 0 005 13h2'/>",
  save: "<path d='M3.7 3.7h10l2.6 2.6v10H3.7zM6.8 3.7v4h5.7v-4M6.8 16.3v-4.7h6.4v4.7'/>",
  eye: "<path d='M2.5 10S5.3 5 10 5s7.5 5 7.5 5-2.8 5-7.5 5-7.5-5-7.5-5z'/><circle cx='10' cy='10' r='2.2'/>",
  eyeOff: "<path d='M4 4l12 12M8 5.3A7.5 7.5 0 0110 5c4.7 0 7.5 5 7.5 5a13 13 0 01-2.2 2.7M12 14.7a7 7 0 01-2 .3c-4.7 0-7.5-5-7.5-5a13 13 0 012.8-3.2'/>",
  speaker: "<path d='M3.3 8v4H6l4 3.2V4.8L6 8zM12.8 7.6a3.4 3.4 0 010 4.8M14.9 5.6a6.2 6.2 0 010 8.8'/>",
  muted: "<path d='M3.3 8v4H6l4 3.2V4.8L6 8zM13 8l4 4M17 8l-4 4'/>",
  play: "<path class='eu-fill' d='M6.8 4.3v11.4L15.8 10z'/>",
  pause: "<path d='M7 5v10M13 5v10' stroke-width='2.6'/>",
  previous: "<path class='eu-fill' d='M14 5v10l-7-5z'/><path d='M5.5 5v10'/>",
  next: "<path class='eu-fill' d='M6 5v10l7-5z'/><path d='M14.5 5v10'/>",
  snap: "<path d='M4.5 3.5v6.3a5.5 5.5 0 0011 0V3.5h-3.3v6.3a2.2 2.2 0 01-4.4 0V3.5zM4.5 6.7h3.3M12.2 6.7h3.3'/>",
  scissors: "<circle cx='5.3' cy='5.7' r='2.1'/><circle cx='5.3' cy='14.3' r='2.1'/><path d='M7.1 6.9l9.4 6.6M7.1 13.1l9.4-6.6'/>",
  trash: "<path d='M4 6h12M8 6V4h4v2M5.6 6l.8 10.5h7.2L14.4 6M8.6 9v4.7M11.4 9v4.7'/>",
  up: "<path d='M10 16V5M6 9l4-4 4 4'/>",
  down: "<path d='M10 4v11M6 11l4 4 4-4'/>",
  star: "<path d='M10 3.2l2.1 4.3 4.7.7-3.4 3.3.8 4.7-4.2-2.2-4.2 2.2.8-4.7-3.4-3.3 4.7-.7z'/>",
  search: "<circle cx='8.8' cy='8.8' r='5'/><path d='M12.5 12.5L17 17'/>",
  more: "<path class='eu-fill' d='M5 8.7a1.3 1.3 0 110 2.6 1.3 1.3 0 010-2.6zM10 8.7a1.3 1.3 0 110 2.6 1.3 1.3 0 010-2.6zM15 8.7a1.3 1.3 0 110 2.6 1.3 1.3 0 010-2.6z'/>",
  close: "<path d='M5 5l10 10M15 5L5 15'/>",
  fit: "<path d='M3.5 7.2V3.5h3.7M12.8 3.5h3.7v3.7M16.5 12.8v3.7h-3.7M7.2 16.5H3.5v-3.7'/><rect x='7' y='7.8' width='6' height='4.4' rx='.6'/>",
  minus: "<path d='M4.5 10h11'/>",
  plus: "<path d='M4.5 10h11M10 4.5v11'/>",
  dropper: "<path d='M11.3 5.7l3 3M13 4.2a1.9 1.9 0 012.8 2.7l-1.9 1.9-2.7-2.7zM12.3 7.7l-7 7-1.6.5.5-1.6 7-7'/>",
  arrowEnd: "<path d='M3 10h13.5M12.7 6.2l3.8 3.8-3.8 3.8'/>",
  arrowBoth: "<path d='M3.5 10h13M7 6.5L3.5 10 7 13.5M13 6.5l3.5 3.5-3.5 3.5'/>",
  alignLeft: "<path d='M4 5h12M4 8.4h7M4 11.7h12M4 15h7'/>",
  alignCenter: "<path d='M4 5h12M6.5 8.4h7M4 11.7h12M6.5 15h7'/>",
  alignRight: "<path d='M4 5h12M9 8.4h7M4 11.7h12M9 15h7'/>",
  check: "<path d='M4.5 10.5l3.5 3.5 7.5-8'/>",
  caret: "<path d='M6.5 8.3l3.5 3.5 3.5-3.5'/>",
  list: "<path d='M3.5 4h5v4h-5zM3.5 12h5v4h-5zM11.5 5h5M11.5 7.5h3M11.5 13h5M11.5 15.5h3'/>",
  film: "<rect x='3' y='4' width='14' height='12' rx='1'/><path d='M6.5 4v12M13.5 4v12M3 8h3.5M3 12h3.5M13.5 8H17M13.5 12H17'/>",
  folder: "<path d='M3 5.5h5l1.6 2H17v8H3z'/>",
  keyboard: "<rect x='2.5' y='5' width='15' height='10' rx='1.5'/><path d='M5.6 8.2h.1M8.5 8.2h.1M11.4 8.2h.1M14.3 8.2h.1M6.6 11.8h6.8'/>",
  warning: "<path d='M10 3.5l7 12.5H3zM10 8.5v3.5M10 14v.1'/>",
} as const;

export type IconName = keyof typeof shapes;

// 화면 틀 문자열에 바로 넣을 아이콘을 만듭니다. 이름은 버튼의 aria-label이나 글자로 따로 전달합니다.
export function iconMarkup(name: IconName, size = 18): string {
  return `<svg class="eu-icon" viewBox="0 0 20 20" width="${size}" height="${size}" aria-hidden="true" focusable="false">${shapes[name]}</svg>`;
}

export type ButtonLook = { icon?: IconName; title?: string; css?: string; iconOnly?: boolean; menu?: boolean };

// 단추의 그림·이름·설명을 같은 틀로 적고 그림만 있는 단추에도 이름을 남깁니다.
export function buttonMarkup(data: string, label: string, { icon: image, title = "", css = "", iconOnly = false, menu = false }: ButtonLook = {}): string {
  return `<button type="button" ${data} class="eu-button${iconOnly ? " eu-icon-button" : ""}${css ? ` ${css}` : ""}"${title ? ` title="${title}"` : ""}` +
    `${iconOnly ? ` aria-label="${label}"` : ""}${menu ? ' aria-haspopup="menu" aria-expanded="false"' : ""}>` +
    `${image ? iconMarkup(image) : ""}${iconOnly ? "" : `<span>${label}</span>`}${menu ? iconMarkup("caret", 13) : ""}</button>`;
}

// 이미 만든 버튼에 붙일 아이콘 요소를 만듭니다.
export function icon(name: IconName, size = 18): SVGElement {
  const holder = document.createElement("template");
  holder.innerHTML = iconMarkup(name, size);
  return holder.content.firstElementChild as SVGElement;
}
