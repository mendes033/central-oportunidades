import { createContext, useCallback, useContext, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { Icon } from './Icon';

// Toast (shadcn-toast, adapt): região viva, ação opcional (ex.: Desfazer), auto-dispensa.

type ToastTone = 'ok' | 'bad' | 'info';
interface ToastAction {
  label: string;
  onClick: () => void;
}
interface ToastItem {
  id: number;
  tone: ToastTone;
  text: string;
  action?: ToastAction;
}
export interface ToastOptions {
  tone?: ToastTone;
  action?: ToastAction;
}
interface ToastApi {
  push: (text: string, options?: ToastOptions) => void;
}

const ToastContext = createContext<ToastApi | null>(null);

export function useToast(): ToastApi {
  const c = useContext(ToastContext);
  if (!c) throw new Error('ToastProvider ausente');
  return c;
}

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const idRef = useRef(0);

  const dismiss = useCallback((id: number) => setItems((l) => l.filter((i) => i.id !== id)), []);

  const push = useCallback(
    (text: string, options: ToastOptions = {}) => {
      const id = ++idRef.current;
      setItems((l) => [...l.slice(-3), { id, text, tone: options.tone ?? 'ok', action: options.action }]);
      window.setTimeout(() => dismiss(id), options.action ? 9000 : options.tone === 'bad' ? 8000 : 5000);
    },
    [dismiss],
  );

  const api = useMemo(() => ({ push }), [push]);

  return (
    <ToastContext.Provider value={api}>
      {children}
      <div className="toasts" role="region" aria-label="Notificações" aria-live="polite">
        {items.map((t) => (
          <div key={t.id} className={`toast toast--${t.tone}`} role={t.tone === 'bad' ? 'alert' : 'status'}>
            <Icon name={t.tone === 'bad' ? 'alert' : t.tone === 'ok' ? 'check' : 'info'} size={18} />
            <span className="toast__text">{t.text}</span>
            {t.action ? (
              <button
                type="button"
                className="toast__action"
                onClick={() => {
                  t.action?.onClick();
                  dismiss(t.id);
                }}
              >
                {t.action.label}
              </button>
            ) : null}
            <button type="button" className="toast__close" aria-label="Dispensar notificação" onClick={() => dismiss(t.id)}>
              <Icon name="x" size={16} />
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}
