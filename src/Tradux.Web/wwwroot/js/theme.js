// Tema escolhido (claro/escuro/sistema), aplicado antes da primeira pintura.
(function applyTheme() {
  try {
    var theme = localStorage.getItem('tradux.theme');
    if (theme === 'light' || theme === 'dark') document.documentElement.setAttribute('data-theme', theme);
  } catch (e) {
    // armazenamento indisponível: segue o sistema
  }
}());
