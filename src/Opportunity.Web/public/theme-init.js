// Aplica o tema antes da primeira pintura (evita flash). Chave igual à de src/hooks.ts.
(function () {
  try {
    var stored = localStorage.getItem('central.theme');
    var dark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
    var theme = stored === 'light' || stored === 'dark' ? stored : dark ? 'dark' : 'light';
    document.documentElement.dataset.theme = theme;
  } catch (e) {
    /* sem armazenamento: o React define o tema depois */
  }
})();
