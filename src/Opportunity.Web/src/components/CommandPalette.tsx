import { useEffect, useMemo, useRef, useState } from 'react';
import { normalizeText } from '../util';
import { Icon } from './Icon';

export interface CommandItem {
  id: string;
  label: string;
  hint?: string;
  run: () => void;
}

/**
 * Paleta de comandos (shadcn-command, adapt) sobre <dialog> nativo.
 * Ctrl/Cmd+K abre; setas navegam; Enter executa; Esc fecha. Combobox/listbox ARIA.
 */
export function CommandPalette({ open, items, onClose }: { open: boolean; items: CommandItem[]; onClose: () => void }) {
  const ref = useRef<HTMLDialogElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);

  useEffect(() => {
    const d = ref.current;
    if (!d) return;
    if (open && !d.open) {
      setQuery('');
      setActive(0);
      d.showModal?.();
      inputRef.current?.focus();
    } else if (!open && d.open) {
      d.close?.();
    }
  }, [open]);

  const filtered = useMemo(() => {
    const q = normalizeText(query.trim());
    return q ? items.filter((i) => normalizeText(`${i.label} ${i.hint ?? ''}`).includes(q)) : items;
  }, [items, query]);

  const activeIdx = Math.min(active, Math.max(0, filtered.length - 1));

  function runItem(item: CommandItem | undefined) {
    if (!item) return;
    onClose();
    item.run();
  }

  return (
    <dialog
      ref={ref}
      className="dialog dialog--palette glass"
      aria-label="Paleta de comandos"
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div className="palette">
        <div className="palette__input">
          <Icon name="search" />
          <input
            ref={inputRef}
            type="text"
            role="combobox"
            aria-expanded="true"
            aria-controls="palette-list"
            aria-activedescendant={filtered[activeIdx] ? `palette-${filtered[activeIdx].id}` : undefined}
            aria-label="Buscar comando ou perfil"
            placeholder="Ir para um perfil ou página…"
            autoComplete="off"
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              setActive(0);
            }}
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown') {
                e.preventDefault();
                setActive((a) => Math.min(filtered.length - 1, a + 1));
              } else if (e.key === 'ArrowUp') {
                e.preventDefault();
                setActive((a) => Math.max(0, a - 1));
              } else if (e.key === 'Enter') {
                e.preventDefault();
                runItem(filtered[activeIdx]);
              }
            }}
          />
          <kbd>Esc</kbd>
        </div>
        <ul id="palette-list" role="listbox" aria-label="Resultados" className="palette__list">
          {filtered.length === 0 ? (
            <li className="palette__empty" role="presentation">
              Nada encontrado.
            </li>
          ) : (
            filtered.map((item, i) => (
              <li
                key={item.id}
                id={`palette-${item.id}`}
                role="option"
                aria-selected={i === activeIdx}
                className="palette__item"
                onMouseMove={() => setActive(i)}
                onClick={() => runItem(item)}
              >
                <span>{item.label}</span>
                {item.hint ? <small className="muted">{item.hint}</small> : null}
              </li>
            ))
          )}
        </ul>
      </div>
    </dialog>
  );
}
