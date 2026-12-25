// Ícones SVG de traço (24×24), criados por DOM — sem texto dentro: o nome
// acessível vem do botão ou de um texto visualmente oculto ao lado.

const NS = 'http://www.w3.org/2000/svg';

const PATHS = {
  chevronRight: ['M9 6l6 6-6 6'],
  chevronDown: ['M6 9l6 6 6-6'],
  arrowLeft: ['M15 6l-6 6 6 6'],
  arrowRight: ['M5 12h14', 'M13 6l6 6-6 6'],
  arrowUp: ['M6 15l6-6 6 6'],
  arrowDown: ['M6 9l6 6 6-6'],
  check: ['M5 12.5l4.5 4.5L19 7.5'],
  checkCircle: ['M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z', 'M8 12.5l2.7 2.7L16 10'],
  alert: ['M12 4l9 16H3z', 'M12 10v4', 'M12 17.5v.01'],
  alertCircle: ['M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z', 'M12 7.5v5', 'M12 16v.01'],
  circle: ['M19 12a7 7 0 1 1-14 0 7 7 0 0 1 14 0z'],
  slash: ['M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z', 'M6 18L18 6'],
  x: ['M6 6l12 12', 'M18 6L6 18'],
  plus: ['M12 5v14', 'M5 12h14'],
  search: ['M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14z', 'M20 20l-4-4'],
  repeat: ['M17 2l4 4-4 4', 'M3 11V9a3 3 0 0 1 3-3h15', 'M7 22l-4-4 4-4', 'M21 13v2a3 3 0 0 1-3 3H3'],
  key: ['M15 9a3 3 0 1 1-6 0 3 3 0 0 1 6 0z', 'M12 12v9', 'M12 17h3', 'M12 20h2'],
  upload: ['M12 15V4', 'M7 9l5-5 5 5', 'M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4'],
  history: ['M3 12a9 9 0 1 0 3-6.7', 'M3 4v4h4', 'M12 8v4l3 2'],
  play: ['M7 5l12 7-12 7z'],
  send: ['M4 12l16-8-6 16-3-7z'],
  table: ['M4 5h16v14H4z', 'M4 10h16', 'M10 10v9'],
  undo: ['M9 14L4 9l5-5', 'M4 9h11a5 5 0 0 1 0 10h-3'],
  redo: ['M15 14l5-5-5-5', 'M20 9H9a5 5 0 0 0 0 10h3'],
  sun: ['M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8z', 'M12 2v2', 'M12 20v2', 'M4.9 4.9l1.4 1.4', 'M17.7 17.7l1.4 1.4', 'M2 12h2', 'M20 12h2', 'M4.9 19.1l1.4-1.4', 'M17.7 6.3l1.4-1.4'],
  moon: ['M20 14.5A8 8 0 0 1 9.5 4 8 8 0 1 0 20 14.5z'],
  filter: ['M4 5h16l-6 8v5l-4 2v-7z'],
  info: ['M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0z', 'M12 11v5', 'M12 8v.01'],
  pen: ['M4 20l4-1 11-11-3-3L5 16z', 'M14 6l3 3'],
  wand: ['M5 19L17 7', 'M15 5l4 4', 'M7 3v3', 'M5.5 4.5h3', 'M19 14v3', 'M17.5 15.5h3'],
  trash: ['M4 7h16', 'M9 7V4h6v3', 'M6 7l1 13h10l1-13'],
  lock: ['M6 11h12v9H6z', 'M8 11V8a4 4 0 0 1 8 0v3'],
  file: ['M6 3h8l4 4v14H6z', 'M14 3v4h4'],
  logo: ['M4 5l6 7-6 7', 'M20 5l-6 7 6 7'], // símbolo >< da marca
  copy: ['M8 8h11v12H8z', 'M5 16V4h11'],
};

/** <svg class="icon"> com os traços do ícone; desconhecido = vazio. */
export function icon(name, className = '') {
  const svg = document.createElementNS(NS, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('class', `icon ${className}`.trim());
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('focusable', 'false');
  for (const d of PATHS[name] ?? []) {
    const path = document.createElementNS(NS, 'path');
    path.setAttribute('d', d);
    svg.append(path);
  }

  return svg;
}
