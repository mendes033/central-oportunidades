import { useState } from 'react';
import { toApiError } from './api';
import { useToast } from './components/Toast';
import { useApi, useProfiles } from './hooks';
import type { Profile } from './types';

/** Executar agora / pausar / retomar, com processamento e feedback. */
export function useProfileActions() {
  const { api } = useApi();
  const { push } = useToast();
  const { refresh } = useProfiles();
  const [busy, setBusy] = useState<string | null>(null);

  const run = async (p: Profile): Promise<void> => {
    setBusy(`${p.id}:run`);
    try {
      const res = await api.runProfile(p.id);
      push(
        res.alreadyActive ? 'Já existe uma execução em andamento para este perfil.' : `Execução iniciada para "${p.name}".`,
        { tone: res.alreadyActive ? 'info' : 'ok' },
      );
      await refresh();
    } catch (e) {
      push(toApiError(e).message, { tone: 'bad' });
    } finally {
      setBusy(null);
    }
  };

  const togglePause = async (p: Profile): Promise<void> => {
    setBusy(`${p.id}:pause`);
    try {
      if (p.paused) {
        await api.resumeProfile(p.id);
        push(`Perfil "${p.name}" retomado.`);
      } else {
        await api.pauseProfile(p.id);
        push(`Perfil "${p.name}" pausado.`, { tone: 'info' });
      }
      await refresh();
    } catch (e) {
      push(toApiError(e).message, { tone: 'bad' });
    } finally {
      setBusy(null);
    }
  };

  return { busy, run, togglePause };
}
