import { useEffect, useRef } from 'react';
import type { ReactNode } from 'react';
import { Button } from './ui';

/**
 * Confirmação destrutiva (shadcn-alert-dialog, adapt) sobre <dialog> nativo:
 * foco preso, Esc fecha, foco inicial no botão seguro ("Cancelar").
 */
export function ConfirmDialog({
  open,
  title,
  children,
  confirmLabel,
  busy = false,
  onConfirm,
  onCancel,
}: {
  open: boolean;
  title: string;
  children: ReactNode;
  confirmLabel: string;
  busy?: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = 'confirm-title';

  useEffect(() => {
    const d = ref.current;
    if (!d) return;
    if (open && !d.open) {
      d.showModal?.();
      d.querySelector<HTMLElement>('[data-autofocus]')?.focus();
    } else if (!open && d.open) {
      d.close?.();
    }
  }, [open]);

  return (
    <dialog
      ref={ref}
      className="dialog glass"
      aria-labelledby={titleId}
      onCancel={(e) => {
        e.preventDefault();
        if (!busy) onCancel();
      }}
      onClick={(e) => {
        if (e.target === e.currentTarget && !busy) onCancel();
      }}
    >
      <div className="dialog__body">
        <h2 id={titleId}>{title}</h2>
        <div className="prose muted">{children}</div>
        <div className="dialog__actions">
          <Button variant="ghost" onClick={onCancel} disabled={busy} data-autofocus>
            Cancelar
          </Button>
          <Button variant="danger" icon="trash" busy={busy} onClick={onConfirm}>
            {confirmLabel}
          </Button>
        </div>
      </div>
    </dialog>
  );
}
