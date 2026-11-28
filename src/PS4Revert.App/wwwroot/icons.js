const ICONS = {
  undo: '<path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/>',
  swap: '<path d="M4 7h13l-3-3"/><path d="M20 17H7l3 3"/>',
  database: '<ellipse cx="12" cy="6" rx="7" ry="3"/><path d="M5 6v6c0 1.7 3.1 3 7 3s7-1.3 7-3V6"/><path d="M5 12v6c0 1.7 3.1 3 7 3s7-1.3 7-3v-6"/>',
  file: '<path d="M7 3h7l5 5v13H7z"/><path d="M14 3v5h5"/>',
  gear: '<circle cx="12" cy="12" r="3"/><path d="M12 2.5v2.2M12 19.3v2.2M4.2 4.2l1.6 1.6M18.2 18.2l1.6 1.6M2.5 12h2.2M19.3 12h2.2M4.2 19.8l1.6-1.6M18.2 5.8l1.6-1.6"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4.5"/><circle cx="12" cy="8.2" r=".7" fill="currentColor" stroke="none"/>',
  external: '<path d="M14 4h6v6"/><path d="M10 14 20 4"/><path d="M19 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2h4"/>',
  power: '<path d="M12 3v8"/><path d="M6.3 7.3a8 8 0 1 0 11.4 0"/>',
  plug: '<path d="M9 3v5M15 3v5"/><path d="M6.5 8h11v3a5.5 5.5 0 0 1-11 0z"/><path d="M12 16.5V21"/>',
  shield: '<path d="M12 3 5 6v5.5c0 4.2 3 7.8 7 9.5 4-1.7 7-5.3 7-9.5V6z"/><path d="m9 12 2 2 4-4"/>',
  refresh: '<path d="M20 11a8 8 0 0 0-14.3-4.6L4 8"/><path d="M4 3.5V8h4.5"/><path d="M4 13a8 8 0 0 0 14.3 4.6L20 16"/><path d="M20 20.5V16h-4.5"/>',
  folder: '<path d="M3.5 7.5a2 2 0 0 1 2-2h4l2 2.5h7a2 2 0 0 1 2 2v7.5a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="m20 20-4.2-4.2"/>',
  check: '<path d="m5 12.5 4.5 4.5L19 7.5"/>',
  alert: '<path d="M12 4 2.5 20h19z"/><path d="M12 10v4.5M12 17.5v.1"/>',
  trash: '<path d="M4 7h16M9.5 7V4.5h5V7M6.5 7l1 13h9l1-13"/>',
  back: '<path d="M15 18l-6-6 6-6"/>',
  console: '<rect x="8" y="3" width="8" height="18" rx="2"/><path d="M12 7v2"/>',
  download: '<path d="M12 4v11"/><path d="m7 10.5 5 5 5-5"/><path d="M4.5 19.5h15"/>',
  upload: '<path d="M12 20V9"/><path d="m7 13.5 5-5 5 5"/><path d="M4.5 4.5h15"/>'
};

const BRAND_MARK_SVG = `
<svg viewBox="0 0 36 36" fill="none">
  <defs>
    <linearGradient id="holoRing" x1="4" y1="4" x2="32" y2="32" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#a855f7"/>
      <stop offset="50%" stop-color="#3b82f6"/>
      <stop offset="100%" stop-color="#06b6d4"/>
    </linearGradient>
  </defs>
  <circle cx="18" cy="18" r="16" fill="#232324" stroke="url(#holoRing)" stroke-width="2.4"/>
  <path d="M13 13a7.5 7.5 0 1 1-1.6 8.2" stroke="#f2f2f5" stroke-width="2.2" stroke-linecap="round"/>
  <path d="M10.5 9.5v4.5H15" stroke="#f2f2f5" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
  <circle cx="18" cy="18" r="2.2" fill="#0a84ff"/>
</svg>`;

const PS4_HERO_SVG = `
<svg viewBox="0 0 64 64" fill="none" stroke="#ffffff" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round">
  <path d="M10 42L18 16h34l-6 18H12"/>
  <path d="M8 46h42l6-14"/>
  <path d="M22 26h18"/>
  <path d="M17 38h22"/>
</svg>`;

const SCHEMATICS = {
  'etapa1-energia': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <path d="M20 12v10M28 12v10"/>
      <path d="M16 22h16v6a8 8 0 0 1-16 0v-6z"/>
      <path d="M24 36v12"/>
      <path d="M40 20l12 12M52 20L40 32" stroke="#ff9f0a"/>
    </svg>`,
  'etapa1-usb-teensy': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <rect x="8" y="20" width="20" height="24" rx="3"/>
      <path d="M14 28h8M14 34h8"/>
      <path d="M28 32h14"/>
      <rect x="42" y="24" width="14" height="16" rx="2" stroke="#0a84ff"/>
      <path d="M46 28v8"/>
    </svg>`,
  'etapa1-pinos-baixo': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <rect x="10" y="16" width="28" height="32" rx="3"/>
      <path d="M18 24v16M24 24v16M30 24v16"/>
      <circle cx="18" cy="36" r="2.2" fill="#0a84ff" stroke="#0a84ff"/>
      <circle cx="24" cy="36" r="2.2" fill="#0a84ff" stroke="#0a84ff"/>
      <circle cx="30" cy="36" r="2.2" fill="#0a84ff" stroke="#0a84ff"/>
      <path d="M48 18v24M43 37l5 5 5-5" stroke="#ff9f0a"/>
    </svg>`,
  'etapa3-remover-usb': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <rect x="8" y="20" width="18" height="24" rx="3"/>
      <path d="M30 24l8 8-8 8"/>
      <rect x="42" y="24" width="14" height="16" rx="2"/>
      <path d="M34 14l8 8M42 14l-8 8" stroke="#ff9f0a"/>
    </svg>`,
  'etapa3-pinos-cima': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <rect x="10" y="16" width="28" height="32" rx="3"/>
      <path d="M18 24v16M24 24v16M30 24v16"/>
      <circle cx="18" cy="28" r="2.2" fill="#30d158" stroke="#30d158"/>
      <circle cx="24" cy="28" r="2.2" fill="#30d158" stroke="#30d158"/>
      <circle cx="30" cy="28" r="2.2" fill="#30d158" stroke="#30d158"/>
      <path d="M48 42V18M43 23l5-5 5 5" stroke="#30d158"/>
    </svg>`,
  'etapa3-reconectar-energia': `
    <svg viewBox="0 0 64 64" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
      <path d="M26 14v10M38 14v10"/>
      <path d="M21 24h22v7a11 11 0 0 1-22 0v-7z"/>
      <path d="M32 42v10"/>
      <path d="M46 16l4 4 8-8" stroke="#30d158"/>
    </svg>`
};

const ABOUT_LOGOS = {
  github: `
    <svg viewBox="0 0 24 24" fill="currentColor">
      <path d="M12 2a10 10 0 0 0-3.16 19.49c.5.09.68-.22.68-.48v-1.7c-2.78.6-3.37-1.34-3.37-1.34-.45-1.15-1.11-1.46-1.11-1.46-.91-.62.07-.61.07-.61 1 .07 1.53 1.03 1.53 1.03.89 1.53 2.34 1.09 2.91.83.09-.65.35-1.09.63-1.34-2.22-.25-4.56-1.11-4.56-4.95 0-1.09.39-1.98 1.03-2.68-.1-.25-.45-1.27.1-2.65 0 0 .84-.27 2.75 1.02a9.56 9.56 0 0 1 5 0c1.91-1.29 2.75-1.02 2.75-1.02.55 1.38.2 2.4.1 2.65.64.7 1.03 1.59 1.03 2.68 0 3.85-2.34 4.7-4.57 4.95.36.31.68.92.68 1.85v2.75c0 .27.18.58.69.48A10 10 0 0 0 12 2z"/>
    </svg>`,
  youtube: `
    <svg viewBox="0 0 24 24" fill="none">
      <rect x="2" y="5" width="20" height="14" rx="4.2" fill="#ff0033"/>
      <path d="M10 9l6 3-6 3V9z" fill="#ffffff"/>
    </svg>`,
  gemini: `
    <svg viewBox="0 0 24 24" fill="none">
      <defs>
        <linearGradient id="geminiGrad" x1="3" y1="3" x2="21" y2="21" gradientUnits="userSpaceOnUse">
          <stop offset="0%" stop-color="#4285f4"/>
          <stop offset="52%" stop-color="#9b72cb"/>
          <stop offset="100%" stop-color="#d96570"/>
        </linearGradient>
      </defs>
      <path d="M12 2c.7 5.2 4.8 9.3 10 10-5.2.7-9.3 4.8-10 10-.7-5.2-4.8-9.3-10-10 5.2-.7 9.3-4.8 10-10z" fill="url(#geminiGrad)"/>
    </svg>`,
  csharp: `
    <svg viewBox="0 0 24 24" fill="none">
      <path d="M12 2.2 20.5 7v10L12 21.8 3.5 17V7z" fill="#68217a"/>
      <path d="M12.2 8.2a3.8 3.8 0 1 0 0 7.6c1.2 0 2.3-.6 3-1.5l-1.5-.9a2.1 2.1 0 0 1-1.5.6 2.1 2.1 0 1 1 0-4.2c.6 0 1.1.2 1.5.6l1.5-.9a3.8 3.8 0 0 0-3-1.3z" fill="#ffffff"/>
      <path d="M16.4 10.2v3.6M18 10.2v3.6M15.4 11.4h3.5M15.4 12.6h3.5" stroke="#ffffff" stroke-width="1.1" stroke-linecap="round"/>
    </svg>`,
  webview2: `
    <svg viewBox="0 0 24 24" fill="none">
      <rect x="2.5" y="4" width="19" height="16" rx="3" fill="#0ea5e9" fill-opacity=".18" stroke="#38bdf8" stroke-width="1.6"/>
      <path d="M2.5 8.5h19" stroke="#38bdf8" stroke-width="1.5"/>
      <circle cx="12" cy="14" r="3.2" stroke="#38bdf8" stroke-width="1.4"/>
      <path d="M8.8 14h6.4M12 10.8c1 1.1 1 5.3 0 6.4" stroke="#38bdf8" stroke-width="1.2"/>
    </svg>`,
  html5: `
    <svg viewBox="0 0 24 24" fill="none">
      <path d="M4 3h16l-1.5 16.2L12 21l-6.5-1.8z" fill="#e34f26"/>
      <path d="M12 4.6v14.8l5.1-1.4L18.3 4.6z" fill="#ef652a"/>
      <path d="M7.5 7.5h9l-.3 2.2H9.9l.2 2.1h5.8l-.6 5-3.3.9-3.3-.9-.2-2.4h2.1l.1 1 1.3.3 1.3-.3.2-1.7H8.1z" fill="#ffffff"/>
    </svg>`,
  css3: `
    <svg viewBox="0 0 24 24" fill="none">
      <path d="M4 3h16l-1.5 16.2L12 21l-6.5-1.8z" fill="#264de4"/>
      <path d="M12 4.6v14.8l5.1-1.4L18.3 4.6z" fill="#2965f1"/>
      <path d="M7.5 7.5h9l-.3 2.2H12l3.8 1.5-.5 5.6-3.3.9-3.3-.9-.2-2.3h2.1l.1 1 1.3.3 1.3-.3.2-1.9H8.3l-.2-2.1h4.1l-4.4-1.8z" fill="#ffffff"/>
    </svg>`,
  javascript: `
    <svg viewBox="0 0 24 24" fill="none">
      <rect x="3" y="3" width="18" height="18" rx="3" fill="#f7df1e"/>
      <path d="M11.2 11.2v5.1c0 1.4-.8 2.2-2.2 2.2-.9 0-1.6-.4-2-1.1l1.4-.8c.2.4.5.5.8.5.4 0 .6-.2.6-.7v-5.2h1.4zm2.4 5.4c.4.6.9 1 1.8 1 .7 0 1.1-.3 1.1-.8 0-.5-.4-.8-1.3-1.1l-.5-.2c-1.3-.5-2-1.2-2-2.4 0-1.2 1-2.2 2.5-2.2 1.1 0 1.9.4 2.4 1.3l-1.3.8c-.3-.5-.6-.7-1.1-.7-.5 0-.8.3-.8.7 0 .5.3.7 1.1 1l.5.2c1.5.6 2.2 1.3 2.2 2.5 0 1.5-1.2 2.4-2.8 2.4-1.5 0-2.5-.7-3-1.7l1.2-.8z" fill="#1e1e1e"/>
    </svg>`,
  innosetup: `
    <svg viewBox="0 0 24 24" fill="none">
      <path d="M12 2.8 20 7v10l-8 4.2L4 17V7z" fill="#30d158" fill-opacity=".2" stroke="#30d158" stroke-width="1.6"/>
      <path d="M4 7l8 4.2L20 7M12 11.2V21.2" stroke="#30d158" stroke-width="1.5"/>
    </svg>`
};

function icon(name, cls = 'ico sm') {
  return `<svg class="${cls}" viewBox="0 0 24 24">${ICONS[name] || ''}</svg>`;
}

function applyIcons(root = document) {
  root.querySelectorAll('svg[data-icon]').forEach(svg => {
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.innerHTML = ICONS[svg.dataset.icon] || '';
  });
}
