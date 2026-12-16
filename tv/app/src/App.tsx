import { useEffect, useRef, useState } from 'preact/hooks';
import { Field } from './Field';
import type { ServiceApi, ServiceLink } from './data/api';

const fields = [
  ['host', 'Сервер', 'IPv4 или имя узла'],
  ['port', 'Порт', 'Сервер FlatBuffers'],
  ['priority', 'Приоритет', 'От 50 до 250'],
] as const;
const states: Record<string, string> = {
  waiting: 'Ожидание видео', starting: 'Запуск захвата', running: 'Захват видео',
  paused: 'Пауза', protected: 'Защищённое видео', failed: 'Ошибка захвата',
};

export function App({ service }: { service?: ServiceApi }) {
  const [link, setLink] = useState<ServiceLink>({ kind: 'checking' });
  const [draft, setDraft] = useState({ host: '', port: '19400', priority: '150' });
  const initialized = useRef(false);
  const [index, select] = useState(0);
  const [before, edit] = useState<string | null>(null);
  const [message, show] = useState('');
  const [busy, setBusy] = useState(false);
  const status = link.kind === 'up' ? link.status : null;
  const connection = status?.hyperhdr;
  const capture = status?.capture;
  const paused = capture?.state === 'paused';

  useEffect(() => {
    if (!service) return;
    const unsubscribe = service.subscribe(next => {
      setLink(next);
      if (next.kind === 'up' && !initialized.current) {
        const h = next.status.outputs.hyperhdr;
        setDraft({ host: h.host, port: String(h.port), priority: String(h.priority) });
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

  async function activate(i: number) {
    if (busy || before !== null) return;
    select(i);
    show('');
    if (i < fields.length) {
      initialized.current = true;
      edit(draft[fields[i][0]]);
      return;
    }
    if (!service) return show('Для запуска нужен телевизор Tizen');
    setBusy(true);
    try {
      if (!status) { await service.start(); return; }
      if (i === 3 && (!draft.host.trim() || !/^\d+$/.test(draft.port) || !/^\d+$/.test(draft.priority)))
        return show('Укажите сервер, числовой порт и приоритет');
      const result = i === 3
        ? await service.setOutputs({ enabled: true, host: draft.host.trim(), port: +draft.port, priority: +draft.priority })
        : await service.command(paused ? 'resume' : 'pause');
      if (!result.ok) show(result.error || 'Ошибка команды');
      else if (i === 3) show('Настройки сохранены');
    } catch (e) {
      show(String(e));
    } finally {
      setBusy(false);
      service.requestStatus();
    }
  }

  const last = connection ? 4 : 3;
  const current = Math.min(index, last);
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (before !== null) return;
      switch (e.keyCode) {
        case 38: select(Math.max(0, current - 1)); break;
        case 40: select(Math.min(last, current + 1)); break;
        case 13: if (!e.repeat) void activate(current); break;
        case 27: case 8: case 10009: window.tizen?.application.getCurrentApplication().exit(); break;
        default: return;
      }
      e.preventDefault();
    };
    document.addEventListener('keydown', key);
    return () => document.removeEventListener('keydown', key);
  });

  return <main>
    <section>
      <small>TIZEN  /  ВИДЕОЗАХВАТ</small>
      <h1>HyperHDR</h1>
      <h2>{!service ? 'Предпросмотр' : !status ? 'Ожидание службы' : !connection ? 'Не настроено'
        : connection.connected ? connection.replies ? 'Подключено' : 'Ожидание ответа' : 'Подключение…'}</h2>
      <p>{connection && capture ? states[capture.state] : 'Укажите адрес сервера HyperHDR'}</p>
      <strong>{capture?.fps ?? 0} FPS</strong>
      <p>64 × 36  ·  RGB  ·  FlatBuffers</p>
      {capture && <p>Запрос {capture.requestWidth}×{capture.requestHeight} · Получено {capture.width ? capture.width + '×' + capture.height : '—'}</p>}
      {capture?.sample && <p>Последний замер<br />{capture.sample}</p>}
      <p class="error">{capture?.error || (!connection?.connected && connection?.lastError) || (link.kind === 'down' && link.detail)}</p>
    </section>
    <section>
      {fields.map(([id, label, hint], i) => <Field key={id} id={id} label={label} hint={hint} numeric={i > 0}
        value={draft[id]} focused={current === i} editing={current === i && before !== null}
        onInput={value => setDraft({ ...draft, [id]: value })}
        onEnd={how => {
          if (how === 'cancel' && before !== null) setDraft({ ...draft, [id]: before });
          edit(null);
          if (how === 'up' || how === 'down') select(Math.max(0, i + (how === 'up' ? -1 : 1)));
        }} />)}
      {[service && !status ? 'Запустить службу' : 'Сохранить и подключить', ...(connection ? [paused ? 'Продолжить' : 'Пауза'] : [])]
        .map((label, i) => <button key={i} tabIndex={-1} disabled={busy} class={current === i + 3 ? 'focused' : ''}
          onClick={() => activate(i + 3)}>{label}</button>)}
      <p aria-live="polite">{message || '↑ ↓   Выбор     ·     OK   Изменить     ·     Назад   Выход'}</p>
    </section>
  </main>;
}
