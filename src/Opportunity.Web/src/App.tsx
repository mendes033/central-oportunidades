import { useEffect, useMemo, useState } from 'react';
import { createApi } from './api';
import { ApiContext, ProfilesContext, hrefs, navigate, useHashRoute, useProfiles, useProfilesPolling, useTheme } from './hooks';
import type { Route } from './hooks';
import { ToastProvider } from './components/Toast';
import { Backdrop } from './components/Backdrop';
import { CommandPalette } from './components/CommandPalette';
import type { CommandItem } from './components/CommandPalette';
import { Icon } from './components/Icon';
import type { IconName } from './components/Icon';
import { Notice } from './components/ui';
import { cx } from './util';
import { OverviewPage } from './pages/OverviewPage';
import { ProfilePage } from './pages/ProfilePage';
import { ProfileFormPage } from './pages/ProfileFormPage';
import { ImportPage } from './pages/ImportPage';
import { SettingsPage } from './pages/SettingsPage';
import { EmptyState, LinkButton } from './components/ui';

const api = createApi();

const NAV: Array<{ key: 'overview' | 'new' | 'settings'; label: string; icon: IconName; href: string }> = [
  { key: 'overview', label: 'Visão geral', icon: 'home', href: hrefs.overview() },
  { key: 'new', label: 'Novo perfil', icon: 'plus', href: hrefs.profileNew() },
  { key: 'settings', label: 'Configurações', icon: 'sliders', href: hrefs.settings() },
];

function activeKey(route: Route): 'overview' | 'new' | 'settings' | null {
  if (route.name === 'settings') return 'settings';
  if (route.name === 'profile-new') return 'new';
  if (route.name === 'overview' || route.name === 'profile' || route.name === 'profile-edit' || route.name === 'profile-import') return 'overview';
  return null;
}

function Page({ route }: { route: Route }) {
  switch (route.name) {
    case 'overview':
      return <OverviewPage />;
    case 'profile':
      return <ProfilePage id={route.id} listingId={route.listingId} />;
    case 'profile-new':
      return <ProfileFormPage id={null} />;
    case 'profile-edit':
      return <ProfileFormPage key={route.id} id={route.id} />;
    case 'profile-import':
      return <ImportPage id={route.id} />;
    case 'settings':
      return <SettingsPage />;
    default:
      return (
        <div className="page">
          <EmptyState icon="question" title="Página não encontrada" action={<LinkButton href={hrefs.overview()} icon="back">Voltar à visão geral</LinkButton>}>
            O endereço não corresponde a nenhuma tela da Central.
          </EmptyState>
        </div>
      );
  }
}

function Frame() {
  const route = useHashRoute();
  const theme = useTheme();
  const { profiles, error } = useProfiles();
  const [palette, setPalette] = useState(false);
  const current = activeKey(route);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setPalette((o) => !o);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // Rola ao topo ao trocar de tela (a lista de anúncios mantém a posição ao abrir o detalhe).
  useEffect(() => {
    if (route.name !== 'profile') window.scrollTo(0, 0);
  }, [route.name]);

  const items = useMemo<CommandItem[]>(
    () => [
      { id: 'go-overview', label: 'Ir para a visão geral', run: () => navigate(hrefs.overview()) },
      { id: 'go-new', label: 'Criar novo perfil', run: () => navigate(hrefs.profileNew()) },
      { id: 'go-settings', label: 'Abrir configurações', run: () => navigate(hrefs.settings()) },
      { id: 'theme', label: theme.theme === 'dark' ? 'Mudar para o tema claro' : 'Mudar para o tema escuro', run: theme.toggle },
      ...(profiles ?? []).flatMap((p) => [
        { id: `p-${p.id}`, label: p.name, hint: 'Abrir perfil', run: () => navigate(hrefs.profile(p.id)) },
        { id: `i-${p.id}`, label: `Importar anúncio em "${p.name}"`, hint: 'Importar', run: () => navigate(hrefs.profileImport(p.id)) },
      ]),
    ],
    [profiles, theme.theme, theme.toggle],
  );

  const offline = error !== null && error.status === 0;

  return (
    <>
      <Backdrop />
      <a className="skip" href="#main">
        Pular para o conteúdo
      </a>
      <header className="topbar">
        <a href={hrefs.overview()} className="brand" aria-label="Central de Oportunidades, visão geral">
          <span className="brand__mark" aria-hidden="true" />
          <strong>Oportunidades</strong>
        </a>
        <nav className="nav" aria-label="Principal">
          {NAV.map((n) => (
            <a key={n.key} href={n.href} className={cx('nav__link', current === n.key && 'is-current')} aria-current={current === n.key ? 'page' : undefined}>
              <Icon name={n.icon} size={18} />
              <span>{n.label}</span>
            </a>
          ))}
        </nav>
        <div className="topbar__tools">
          <button type="button" className="iconbtn" aria-label="Buscar perfis e comandos (Ctrl+K)" title="Buscar (Ctrl+K)" onClick={() => setPalette(true)}>
            <Icon name="search" />
          </button>
          <button type="button" className="iconbtn" aria-label={theme.theme === 'dark' ? 'Mudar para o tema claro' : 'Mudar para o tema escuro'} title={theme.theme === 'dark' ? 'Tema claro' : 'Tema escuro'} onClick={theme.toggle}>
            <Icon name={theme.theme === 'dark' ? 'sun' : 'moon'} />
          </button>
        </div>
      </header>
      {offline ? (
        <div className="offline">
          <Notice tone="bad" role="alert" title="Serviço local indisponível">
            A Central não consegue falar com o serviço no seu computador. Os dados na tela podem estar desatualizados; a tela tenta de novo sozinha a cada 30 s.
          </Notice>
        </div>
      ) : null}
      <main id="main" tabIndex={-1}>
        <Page route={route} />
      </main>
      <CommandPalette open={palette} items={items} onClose={() => setPalette(false)} />
    </>
  );
}

export default function App() {
  const profiles = useProfilesPolling(api);
  const ctx = useMemo(() => ({ api, isDemo: false }), []);
  return (
    <ApiContext.Provider value={ctx}>
      <ProfilesContext.Provider value={profiles}>
        <ToastProvider>
          <Frame />
        </ToastProvider>
      </ProfilesContext.Provider>
    </ApiContext.Provider>
  );
}
