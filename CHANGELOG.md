# Changelog

## v1.0.0

- Empacotado como XLL único com Excel-DNA (`CryptoRtdXll64-packed.xll` e `CryptoRtdXll-packed.xll`), sem necessidade de registro COM manual.
- Projeto .NET Framework 4.8 com `Binance.Net` e `CryptoExchange.Net` vendorizados e `Newtonsoft.Json` 13.0.3.
- Correções no servidor RTD:
  - credenciais da Binance opcionais para dados públicos;
  - sintaxe `BINANCE_CANDLE` aceita `(origin, instrument, interval, field)` e também `(origin, instrument, field, interval)`;
  - parse do argumento numérico (`depth`/`interval`) corrigido.
- Instalador Inno Setup por usuário (sem admin), com auto-load no Excel e desinstalação limpando registro.
- Planilha de exemplo com fórmulas RTD.
- CI/CD com build, verificação do empacotamento, instalador, GitHub Releases em tags `v*` e página do projeto no GitHub Pages.
