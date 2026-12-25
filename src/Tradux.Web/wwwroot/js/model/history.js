// Desfazer/refazer das mudanças do DE-PARA. Módulo puro: guarda instantâneos
// (o chamador decide o que entra; o editor guarda os mapeamentos). Edições
// seguidas com a mesma chave (ex.: digitar uma constante) viram um passo só.

export const emptyHistory = () => ({ past: [], future: [], lastKey: null, lastAt: 0 });

export function record(history, snapshot, { key = null, now = Date.now(), limit = 50, coalesceMs = 1200 } = {}) {
  if (key && key === history.lastKey && now - history.lastAt < coalesceMs) return { ...history, lastAt: now };
  return { past: [...history.past, snapshot].slice(-limit), future: [], lastKey: key, lastAt: now };
}

export const canUndo = (history) => history.past.length > 0;
export const canRedo = (history) => history.future.length > 0;

/** { history, snapshot } com o estado a restaurar, ou null. */
export function undo(history, current) {
  if (!canUndo(history)) return null;
  return {
    history: { past: history.past.slice(0, -1), future: [current, ...history.future], lastKey: null, lastAt: 0 },
    snapshot: history.past[history.past.length - 1],
  };
}

export function redo(history, current) {
  if (!canRedo(history)) return null;
  return {
    history: { past: [...history.past, current], future: history.future.slice(1), lastKey: null, lastAt: 0 },
    snapshot: history.future[0],
  };
}
