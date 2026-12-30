# Documentação do Goodb

Esta documentação tem duas partes:

- **Usar o Goodb** — para quem desenvolve aplicações com o Goodb: [primeiros passos](getting-started.md), guias, referência, diagnósticos e resumo de benchmarks.
- **Contribuir** — para quem trabalha no próprio Goodb: [build e testes do repositório](../contributing/index.md), arquitetura, decisões de design, fontes do SpecKit e tabelas brutas de benchmarks (em inglês).

As páginas marcadas com "(em inglês)" ainda não têm tradução.

## Roteiros de leitura

Para começar:

- Siga os [primeiros passos](getting-started.md) de uma pasta vazia até a primeira query.
- Confira o [status das funcionalidades](../status.md) (em inglês).
- Veja a comparação no [resumo de benchmarks](../benchmarks/index.md) (em inglês).

Para usar o Goodb em uma aplicação:

- Aprenda [fundamentos do schema](../guides/schema-basics.md), [tipos, constraints e índices](../guides/types-and-constraints.md) e [referências e coleções](../guides/references-and-collections.md) (em inglês).
- Aprenda [queries](../guides/queries.md), [shapes, joins e subqueries](../guides/shapes-joins-and-subqueries.md) e [mutations](../guides/mutations.md) (em inglês).
- Agrupe escritas com [sessões e transações](../guides/sessions-and-transactions.md) (em inglês).
- Mantenha os tenants separados com [valores de sessão e policies](../guides/multi-tenancy.md) (em inglês).
- Altere um banco de dados com [migrations](../guides/migrations.md) (em inglês).
- [Teste contra um PostgreSQL real](../guides/testing.md) (em inglês), um banco por teste.
- Avance com [tipos em C# e recursos do banco](../guides/custom-types-and-database-features.md) e [grupos, coleções, funções e SQL](../guides/advanced-units.md) (em inglês).
- Mapeie um schema sobre um [banco de dados existente](../guides/existing-databases.md) (em inglês).
- Veja os diagnósticos enquanto escreve, com o [language server no Zed](../guides/language-server-zed.md) (em inglês).

Referência:

- Consulte [nomes e código gerado](../guides/naming-and-generated-code.md) (em inglês).
- Consulte os [diagnósticos](../diagnostics/index.md) de compilação e migration (em inglês).
- Entregue a um agente de código o [llms.txt](../../llms.txt) (em inglês): a linguagem e os erros a evitar em um único arquivo, com links para o restante.

Para contribuir com o Goodb:

- Comece por [Contribuir](../contributing/index.md) (em inglês).
