import { useEffect, useRef, useState } from 'preact/hooks';
import { Field } from './Field';
import type { ServiceApi, ServiceLink, Target, Tuning } from './data/api';

const methods = { plane: 'Video Plane', screen: 'Capture Screen', auto: 'Авто' };
const options: { id: keyof Tuning; label: string; values: (string | number | boolean)[] }[] = [
  { id: 'method', label: 'Захват', values: ['auto', 'screen', 'plane'] },
  { id: 'width', label: 'Разрешение', values: [240, 320, 480, 960] },
  { id: 'fec', label: 'Коррекция потерь', values: [true, false] },
  { id: 'fps', label: 'Лимит FPS', values: [0, 5, 10, 12, 15, 20, 24, 25, 30, 50, 60] },
  { id: 'idleMs', label: 'Опрос без видео', values: [50, 100, 200, 300, 500, 1000] },
  { id: 'blankMs', label: 'Задержка до затемнения', values: [0, 200, 500, 700, 1000, 2000, 5000] },
];
function display(t: Tuning, id: keyof Tuning) {
  switch (id) {
    case 'fec': return t.fec ? 'Вкл' : 'Выкл';
    case 'method': return methods[t.method];
    case 'width': return t.width + ' × ' + (t.width === 240 ? 136 : t.width * 9 / 16);
    case 'fps': return t.fps || 'Без лимита';
    default: return t[id] + ' мс';
  }
}

const states: Record<string, string> = {
  waiting: 'Ожидание видео', starting: 'Запуск захвата', running: 'Запуск…',
  paused: 'На паузе', protected: 'Защищённое видео', failed: 'Ошибка захвата',
};
const fields = [['host', 'Сервер'], ['port', 'Порт UDP']] as const;
const icons = {
  pause: 'M5 4h5v16H5zm9 0h5v16h-5z',
  play: 'M6 3l15 9-15 9z',
  settings: 'M2 6h4V4h4v2h12v2H10v2H6V8H2zm0 10h12v-2h4v2h4v2h-4v2h-4v-2H2z',
};
const toDraft = (t: Target) => ({ ...t, port: String(t.port) });

export function App({ service }: { service?: ServiceApi }) {
  const [link, setLink] = useState<ServiceLink>({ kind: 'checking' });
  const [draft, setDraft] = useState<ReturnType<typeof toDraft> | null>(null);
  const [expanded, expand] = useState(false);
  const [index, select] = useState(0);
  const [before, edit] = useState<string | null>(null);
  const [message, show] = useState('');
  const [busy, setBusy] = useState(false);
  const initialized = useRef(false);
  const status = link.kind === 'up' ? link.status : null;
  const target = status?.outputs.lumo;
  const capture = status?.capture;
  const paused = capture?.state === 'paused';
  const save = expanded ? fields.length + options.length : 1;
  const last = draft ? (expanded ? save : 2) : status?.lumo ? 1 : 0;

  useEffect(() => {
    if (!service) return;
    let launched = false;
    let startingUntil = 0;
    let timer: number;
    const poll = () => {
      if (!document.hidden) service.requestStatus();
      timer = window.setTimeout(poll, Date.now() < startingUntil ? 200 : 1000);
    };
    const unsubscribe = service.subscribe(next => {
      if (next.kind === 'up') {
        startingUntil = 0;
        if (!initialized.current && !next.status.lumo) {
          setDraft(toDraft(next.status.outputs.lumo));
        }
        initialized.current = true;
      } else if (next.kind === 'down' && next.reason === 'not-running' && !launched) {
        launched = true;
        startingUntil = Date.now() + 3000;
        service.start().catch(e => {
          startingUntil = 0;
          setLink(next);
          show(e.message);
        });
        return;
      } else if (Date.now() < startingUntil) return;
      setLink(next);
    });
    const onVisible = () => { if (!document.hidden) service.requestStatus(); };
    document.addEventListener('visibilitychange', onVisible);
    poll();
    return () => {
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
      unsubscribe();
    };
  }, [service]);

  function settings(all: boolean) {
    if (!target) return;
    setDraft(toDraft(target));
    expand(all);
    select(0);
    show('');
  }

  function cycle(i: number, step: number) {
    const option = options[i - fields.length];
    if (!draft || !expanded || !option || busy) return;
    const { id, values } = option;
    const pos = values.indexOf(draft[id]);
    setDraft({ ...draft, [id]: values[(pos + step + values.length) % values.length] });
  }

  async function activate(i: number) {
    if (busy || before !== null || !service || link.kind === 'checking') return;
    show('');
    if (draft && i !== save) {
      if (!expanded && i === 2) { expand(true); select(1); return; }
      select(i);
      if (i < fields.length) edit(draft[fields[i][0]]);
      else cycle(i, 1);
      return;
    }
    if (!draft && target && (i === 1 || !target.enabled)) return settings(!!target.enabled);
    setBusy(true);
    try {
      if (!status) { await service.start(); return; }
      if (draft && (!draft.host.trim() || !/^\d+$/.test(draft.port) || +draft.port < 1 || +draft.port > 65535)) {
        if (draft.host.trim()) expand(true);
        show('Проверьте адрес и порт');
        select(draft.host.trim() ? 1 : 0);
        return;
      }
      if (draft && target?.enabled && JSON.stringify(draft) === JSON.stringify(toDraft(target))) {
        setDraft(null);
        select(0);
        return;
      }
      const result = draft
        ? await service.setOutputs({ ...draft, enabled: true, host: draft.host.trim(), port: +draft.port })
        : await service.command(paused ? 'resume' : 'pause');
      if (!result.ok) show(result.error || 'Ошибка команды');
      else { setDraft(null); select(0); }
    } catch (e) {
      show(String(e));
    } finally {
      setBusy(false);
      service.requestStatus();
    }
  }

  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (before !== null || busy) return;
      switch (e.keyCode) {
        case 38: select(Math.max(0, index - 1)); break;
        case 40: select(Math.min(last, index + 1)); break;
        case 37: case 39:
          if (draft && !expanded && index > 0) select(e.keyCode === 37 ? 1 : 2);
          else if (draft) cycle(index, e.keyCode === 37 ? -1 : 1);
          else select(e.keyCode === 37 ? 0 : last);
          break;
        case 13: if (!e.repeat) void activate(Math.min(index, last)); break;
        case 27: case 8: case 10009:
          if (draft && expanded && !draft.enabled) { expand(false); select(0); }
          else if (draft && draft.enabled) { setDraft(null); select(1); }
          else window.tizen?.application.getCurrentApplication().exit();
          show('');
          break;
        default: return;
      }
      e.preventDefault();
    };
    document.addEventListener('keydown', key);
    return () => document.removeEventListener('keydown', key);
  });

  const action = (i: number, label: string, icon?: keyof typeof icons) =>
    <button type="button" tabIndex={-1} disabled={busy} class={index === i ? 'focused' : ''} onClick={() => activate(i)}>
      {icon && <svg viewBox="0 0 24 24" aria-hidden="true"><path d={icons[icon]} /></svg>}{label}
    </button>;
  const logo = <img class="mark" src="./assets/lumo.svg" alt="" />;
  const error = message || (link.kind === 'down' && link.detail);
  if (draft) return <main>
    <section class={expanded ? 'settings' : 'setup'}>
      <h1>{logo}{expanded ? 'Настройки' : 'Lumo Streamer'}</h1>
      {fields.slice(0, expanded ? 2 : 1).map(([id,label], i) =>
        <Field key={id} id={id} label={label} numeric={i > 0}
          value={draft[id]} focused={index === i} editing={index === i && before !== null}
          onSelect={() => activate(i)}
          onInput={value => setDraft({ ...draft, [id]: value })}
          onEnd={how => {
            if (how === 'cancel' && before !== null) setDraft({ ...draft, [id]: before });
            edit(null);
            if (how !== 'cancel') select(how === 'up' ? Math.max(0, i - 1) : i + 1);
          }} />)}
      {expanded && options.map(({id, label}, n) => {
        const i = fields.length + n;
        return <button key={id} class={'choice' + (index === i ? ' focused' : '')} tabIndex={-1} onClick={() => activate(i)}>
          <span>{label}</span><b>‹　{display(draft, id)}　›</b>
        </button>;
      })}
      <nav>{action(save, draft.enabled ? 'Сохранить' : 'Запустить', draft.enabled ? undefined : 'play')}
        {!expanded && action(2, 'Настройки', 'settings')}</nav>
      <p class="error" role="alert">{error}</p>
    </section>
  </main>;

  const problem = error || capture?.error || status?.lumo?.lastError;
  const live = capture?.state === 'running' && !status?.lumo?.lastError && !!status?.lumo?.framesSent;
  return <main>
    <section class="home">
      {logo}
      <h1>Lumo Streamer</h1>
      <p class={'state' + (live ? ' live' : '')}>
        {!service ? 'Предпросмотр' : !status ? link.kind === 'down' ? 'Служба недоступна' : 'Запуск…'
          : !status.lumo ? 'Настройка сервера' : status.lumo.lastError ? 'Ошибка отправки'
          : live ? 'Идёт передача' : states[status.capture.state]}
        {live && !!capture?.fps && <span>{capture.fps} FPS</span>}
      </p>
      <nav>{status?.lumo ? <>{action(0, paused ? 'Продолжить' : 'Пауза', paused ? 'play' : 'pause')}
        {action(1, 'Настройки', 'settings')}</> : status ? action(0, 'Настроить') : link.kind === 'down' && action(0, 'Повторить')}</nav>
      <p class="error" role="alert">{problem}</p>
    </section>
  </main>;
}
