// Only the wave canvas is scaled. Text, artwork and the rest of the UI stay at display resolution.
export const WAVE_QUALITIES = [
  { id: "performance", label: "Performance", maxHeight: 720, samples: 0 },
  { id: "balanced", label: "Balanced", maxHeight: 1080, samples: 0 },
  { id: "high", label: "High", maxHeight: 1440, samples: 4 },
];

export const waveQualityOf = id => WAVE_QUALITIES.find(q => q.id === id) || WAVE_QUALITIES.at(-1);

export function waveSize(quality) {
  const scale = window.__xmbRenderScale;
  const dpi = window.devicePixelRatio || 1;
  const ratio = Math.min(scale ? dpi * scale : Math.min(dpi, 2),
    quality.maxHeight / Math.max(1, window.innerHeight));
  return {
    w: Math.max(1, Math.floor(window.innerWidth * ratio)),
    h: Math.max(1, Math.round(window.innerHeight * ratio)),
  };
}
