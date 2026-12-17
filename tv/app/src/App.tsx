import { useEffect, useRef, useState } from 'preact/hooks';
import { Field } from './Field';
import type { ServiceApi, ServiceLink, Tuning } from './data/api';

const defaults: Tuning = { fec: true, method: 'auto', width: 240, fps: 0, idleMs: 300, blankMs: 700 };
const methods = { plane: 'Video Plane', screen: 'Capture Screen', auto: 'Авто' };
const options: { id: keyof Tuning; label: string; values: (string | number | boolean)[]; hint: string }[] = [
  { id: 'method', label: 'Метод', values: ['plane', 'screen', 'auto'], hint: 'Авто сравнивает два метода при запуске' },
  { id: 'width', label: 'Запрос', values: [240, 320, 480, 960], hint: 'Телевизор может вернуть другой размер' },
  { id: 'fec', label: 'Коррекция потерь', values: [true, false], hint: 'FEC восстанавливает один потерянный пакет на кадр' },
  { id: 'fps', label: 'Лимит FPS', values: [0, 5, 10, 12, 15, 20, 24, 25, 30, 50, 60], hint: 'Верхний предел частоты захвата' },
  { id: 'idleMs', label: 'Опрос без видео', values: [50, 100, 200, 300, 500, 1000], hint: 'Интервал после серии пропусков' },
  { id: 'blankMs', label: 'Чёрный кадр', values: [0, 200, 500, 700, 1000, 2000, 5000], hint: 'Задержка при потере видео' },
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

const fields = [
  ['host', 'Сервер', 'IPv4 или имя узла'],
  ['port', 'Порт', 'UDP'],
] as const;
const states: Record<string, string> = {
  waiting: 'Ожидание видео', starting: 'Запуск захвата', running: 'Захват видео',
  paused: 'Пауза', protected: 'Защищённое видео', failed: 'Ошибка захвата',
};

export function App({ service }: { service?: ServiceApi }) {
  const [link, setLink] = useState<ServiceLink>({ kind: 'checking' });
  const [draft, setDraft] = useState({ host: '', port: '19400' });
  const [capturePage, setCapturePage] = useState(false);
  const [tuning, setTuning] = useState(defaults);
  const initialized = useRef(false);
  const [index, select] = useState(0);
  const [before, edit] = useState<string | null>(null);
  const [message, show] = useState('');
  const [busy, setBusy] = useState(false);
  const status = link.kind === 'up' ? link.status : null;
  const connection = status?.lumo;
  const capture = status?.capture;
  const paused = capture?.state === 'paused';

  useEffect(() => {
    if (!service) return;
    const unsubscribe = service.subscribe(next => {
      setLink(next);
      if (next.kind === 'up' && !initialized.current) {
        const h = next.status.outputs.lumo;
        const { method, width, fec, fps, idleMs, blankMs } = h;
        setTuning({ method, width, fec, fps, idleMs, blankMs });
        setDraft({ host: h.host, port: String(h.port) });
        initialized.current = true;
      }
    });
    let launched = false;
    const poll = () => {
      if (document.hidden) return;
      service.requestStatus();
    };
    const autoStart = service.subscribe(next => {
      if (!launched && next.kind === 'down' && next.reason === 'not-running') {
        launched = true;
        service.start().catch(e => show(e.message));
      }
    });
    poll();
    const timer = setInterval(poll, 1000);
    return () => { clearInterval(timer); unsubscribe(); autoStart(); };
  }, [service]);

  const rows = capturePage ? options.length : fields.length;
  const save = rows + 1;
  const last = save + (capturePage ? 1 : 0) + (connection ? 1 : 0);
  const current = Math.min(index, last);

  function cycle(i: number, step: number) {
    if (!capturePage || i < 1 || i > rows || busy) return;
    const { id, values } = options[i - 1];
    const pos = values.indexOf(tuning[id]);
    const value = values[(pos + step + values.length) % values.length];
    setTuning({ ...tuning, [id]: value });
    show('Изменения не сохранены');
  }

  async function activate(i: number) {
    if (busy || before !== null) return;
    select(i);
    if (i === 0) { setCapturePage(!capturePage); return; }
    if (i <= rows) {
      if (capturePage) return cycle(i, 1);
      initialized.current = true;
      edit(draft[fields[i - 1][0]]);
      return;
    }
    if (capturePage && i === save + 1) {
      setTuning(defaults);
      return show('Выбраны настройки по умолчанию. Нажмите «Применить»');
    }
    if (!service) return show('Для запуска нужен телевизор Tizen');
    show('');
    setBusy(true);
    try {
      if (!status) { await service.start(); return; }
      if (i === save && (!draft.host.trim() || !/^\d+$/.test(draft.port)))
        return show('Проверьте адрес и порт на странице «Сервер»');
      const result = i === save
        ? await service.setOutputs({ ...tuning, enabled: true, host: draft.host.trim(), port: +draft.port })
        : await service.command(paused ? 'resume' : 'pause');
      if (!result.ok) show(result.error || 'Ошибка команды');
      else if (i === save) show(paused ? 'Сохранено. Для запуска выберите «Продолжить»' : 'Настройки применены');
    } catch (e) {
      show(String(e));
    } finally {
      setBusy(false);
      service.requestStatus();
    }
  }

  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (before !== null) return;
      switch (e.keyCode) {
        case 38: select(Math.max(0, current - 1)); break;
        case 40: select(Math.min(last, current + 1)); break;
        case 37: case 39:
          if (current === 0) setCapturePage(!capturePage);
          else cycle(current, e.keyCode === 37 ? -1 : 1);
          break;
        case 13: if (!e.repeat) void activate(current); break;
        case 27: case 8: case 10009:
          if (capturePage) { setCapturePage(false); select(0); }
          else window.tizen?.application.getCurrentApplication().exit();
          break;
        default: return;
      }
      e.preventDefault();
    };
    document.addEventListener('keydown', key);
    return () => document.removeEventListener('keydown', key);
  });

  const action = (i: number, label: string) => <button type="button" tabIndex={-1}
    disabled={busy} class={current === i ? 'focused' : ''} onClick={() => activate(i)}>{label}</button>;

  return <main>
    <section>
      <small>TIZEN  /  ВИДЕОЗАХВАТ  1.4.22</small>
      <h1>Lumo</h1>
      <h2>{!service ? 'Предпросмотр' : !status ? 'Ожидание службы' : !connection ? 'Не настроено'
        : connection.lastError ? 'Ошибка UDP' : connection.framesSent ? 'UDP без подтверждений' : 'Ожидание кадра'}</h2>
      <p>{connection && capture ? states[capture.state] : 'Укажите адрес сервера Lumo'}</p>
      <strong>{capture?.fps ?? 0} FPS</strong>
      <p>NV12 · UDP{status?.outputs.lumo.fec ? ' + FEC' : ''}</p>
      {connection && <p>Отправлено кадров {connection.framesSent} · Ошибок {connection.sendErrors}</p>}
      {capture?.method && <p>Метод · {capture.method}{capture.code ? ' · код ' + capture.code : ''}</p>}
      {capture?.comparison && <p>{capture.comparison}</p>}
      {capture && <p>Запрос {capture.requestWidth}×{capture.requestHeight} · Получено {capture.width ? capture.width + '×' + capture.height : '—'}</p>}
      {capture?.sample && <p>Последний замер<br />{capture.sample}</p>}
      <p class="error">{capture?.error || (link.kind === 'down' && link.detail) || connection?.lastError}</p>
    </section>
    <section>
      {action(0, capturePage ? '‹  Сервер     /     ЗАХВАТ' : 'СЕРВЕР     /     Захват  ›')}
      {capturePage ? options.map(({ id, label, hint }, i) =>
        <button key={id} tabIndex={-1} class={'choice' + (current === i + 1 ? ' focused' : '')}
          onClick={() => activate(i + 1)}>
          <span>{label}<span class="out-field-hint">{hint}</span></span>
          <span>‹　{display(tuning, id)}　›</span>
        </button>) : fields.map(([id, label, hint], i) => <Field key={id} id={id} label={label} hint={hint} numeric={i > 0}
        value={draft[id]} focused={current === i + 1} editing={current === i + 1 && before !== null}
        onInput={value => setDraft({ ...draft, [id]: value })}
        onEnd={how => {
          if (how === 'cancel' && before !== null) setDraft({ ...draft, [id]: before });
          edit(null);
          if (how === 'up' || how === 'down') select(i + (how === 'up' ? 0 : 2));
        }} />)}
      {action(save, service && !status ? 'Запустить службу' : 'Применить и сохранить')}
      {capturePage && action(save + 1, 'Вернуть настройки захвата по умолчанию')}
      {connection && action(last, paused ? 'Продолжить' : 'Пауза')}
      <p aria-live="polite">{message || '↑ ↓  Выбор    ·    ← →  Изменить    ·    OK  Подтвердить'}</p>
    </section>
  </main>;
}
