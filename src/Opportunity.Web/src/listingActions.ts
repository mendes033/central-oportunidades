import { useState } from 'react';
import { toApiError } from './api';
import { useToast } from './components/Toast';
import { useApi } from './hooks';
import type { Listing, ListingState } from './types';

const MESSAGES: Record<ListingState, string> = {
  new: 'Anúncio voltou para "novos".',
  favorite: 'Adicionado aos favoritos.',
  discarded: 'Anúncio descartado.',
  purchased: 'Marcado como comprado.',
};

/** Ações por anúncio (estado e reanálise) com estado de processamento e toasts. */
export function useListingActions(onUpdated: (l: Listing) => void) {
  const { api } = useApi();
  const { push } = useToast();
  const [busy, setBusy] = useState<string | null>(null);

  const setState = async (l: Listing, next: ListingState, undoable = true): Promise<void> => {
    const previous = l.state;
    setBusy(`${l.id}:${next}`);
    try {
      const updated = await api.setListingState(l.profileId, l.id, next);
      onUpdated(updated);
      push(
        MESSAGES[next],
        next === 'discarded' && undoable
          ? { action: { label: 'Desfazer', onClick: () => void setState(updated, previous, false) } }
          : undefined,
      );
    } catch (e) {
      push(toApiError(e).message, { tone: 'bad' });
    } finally {
      setBusy(null);
    }
  };

  const reanalyze = async (l: Listing): Promise<void> => {
    setBusy(`${l.id}:reanalyze`);
    try {
      const updated = await api.reanalyze(l.profileId, l.id);
      onUpdated(updated);
      push('Nova versão da análise criada. As anteriores foram preservadas.');
    } catch (e) {
      push(toApiError(e).message, { tone: 'bad' });
    } finally {
      setBusy(null);
    }
  };

  return { busy, setState, reanalyze };
}
