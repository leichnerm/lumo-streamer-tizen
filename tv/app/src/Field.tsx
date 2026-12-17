import { useEffect, useRef } from 'preact/hooks';

/** How an edit ended: OK / Done, Back / Cancel, or ▲▼ out of the field. */
export type EditEnd = 'commit' | 'cancel' | 'up' | 'down';

// Tizen IME keys: Done and Cancel of the on-screen keyboard.
const KEY_DONE = 65376;
const KEY_CANCEL = 65385;

export interface FieldProps {
  id: string;
  label: string;
  onSelect: () => void;
  value: string;
  numeric?: boolean;
  focused: boolean;
  editing: boolean;
  onInput: (value: string) => void;
  onEnd: (how: EditEnd) => void;
}

/**
 * A settings row with a text input. The focus manager highlights it; OK (editing = true) gives
 * the input the real focus, which opens the TV's keyboard. While it has the focus the input
 * keeps every key from the app's remote handler (Backspace deletes, ◀▶ move the cursor).
 */
export function Field(p: FieldProps) {
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    if (p.editing && document.activeElement !== el) {
      el.focus();
      const end = el.value.length;
      try { el.setSelectionRange(end, end); } catch { /* not a text input */ }
    } else if (!p.editing && document.activeElement === el) {
      el.blur();
    }
  }, [p.editing]);

  const onKeyDown = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (!p.editing) return;
    let how: EditEnd | null = null;
    switch (e.keyCode) {
      case 13: case KEY_DONE: how = 'commit'; break;
      case 27: case 10009: case KEY_CANCEL: how = 'cancel'; break;
      case 38: how = 'up'; break;
      case 40: how = 'down'; break;
    }
    if (how) {
      e.preventDefault();
      p.onEnd(how);
    }
  };

  return (
    <div onClick={p.onSelect} class={`out-field${p.focused ? ' focused' : ''}${p.editing ? ' editing' : ''}`}>
      <div class="out-field-text">
        <label for={p.id} class="out-field-label">{p.label}</label>
      </div>
      <input
        ref={ref}
        id={p.id}
        class="out-input ui-num"
        type="text"
        inputMode={p.numeric ? 'numeric' : 'url'}
        autocomplete="off"
        readOnly={!p.editing}
        placeholder={p.numeric ? "19400" : "IP или имя сервера"}
        spellcheck={false}
        maxLength={p.numeric ? 5 : 253}
        value={p.value}
        tabIndex={-1}
        onInput={(e) => p.onInput((e.currentTarget as HTMLInputElement).value)}
        onKeyDown={onKeyDown}
        // The keyboard closed some other way: keep what was typed.
        onBlur={() => { if (p.editing) p.onEnd('commit'); }}
      />
    </div>
  );
}
