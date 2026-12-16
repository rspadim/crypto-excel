# Dependências vendorizadas

Cópias mínimas das bibliotecas usadas pelo add-in, incluídas para builds reproduzíveis sem depender de repositórios externos:

- `Binance.Net/` — fork [`mdvx/Binance.Net`](https://github.com/mdvx/Binance.Net), original de JKorf (MIT). Ajustes locais: `TargetFramework=net48`, `Newtonsoft.Json` 13.0.3 e `GeneratePackageOnBuild=false`.
- `CryptoExchange.Net/` — fork [`mdvx/CryptoExchange.Net`](https://github.com/mdvx/CryptoExchange.Net), original de JKorf (MIT). Ajustes locais: `TargetFramework=net48`, `Newtonsoft.Json` 13.0.3 e `GeneratePackageOnBuild=false`.

As licenças originais estão preservadas em cada pasta.
