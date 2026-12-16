export const STAGE_W = 1920;
export const STAGE_H = 1080;

export function fitStage(stage: HTMLElement): () => void {
  const apply = () => {
    const scale = Math.min(window.innerWidth / STAGE_W, window.innerHeight / STAGE_H);
    const s = stage.style;
    s.width = `${STAGE_W}px`;
    s.height = `${STAGE_H}px`;
    s.position = 'absolute';
    s.left = `${(window.innerWidth - STAGE_W * scale) / 2}px`;
    s.top = `${(window.innerHeight - STAGE_H * scale) / 2}px`;
    s.transformOrigin = '0 0';
    s.transform = Math.abs(scale - 1) < 0.001 ? '' : `scale(${scale})`;
  };
  apply();
  window.addEventListener('resize', apply);
  return () => window.removeEventListener('resize', apply);
}
