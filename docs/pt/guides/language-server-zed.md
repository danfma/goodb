# O language server no Zed

Ele mostra os diagnósticos do build em arquivos `.goql` e migrations enquanto são escritos. Em arquivos `.goql`, ele também colore os nomes pelo que são, vai à declaração de um nome (**editor: go to definition**) e mostra o que há para saber dele sob o cursor (**editor: hover**): a declaração, a coluna de um membro, o tipo de um `let`, a assinatura C# de uma query ou mutation. Ele também [completa](#autocompletar) o que você escreve ali e [encontra onde um nome é usado](#onde-um-nome-é-usado-e-o-que-um-arquivo-declara).

O language server (`Goodb.LanguageServer`) está no nuget.org a partir da `0.1.0-alpha.2`, com um pacote nativo para cada plataforma (`linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64` e um fallback gerenciado `any`). A extensão do Zed ainda não foi publicada, então ela continua vindo de um clone do repositório.

## 1. O servidor

Escolha um.

**Uma ferramenta local do .NET** do seu projeto, que fixa a versão do servidor junto com a dos pacotes:

```sh
dotnet new tool-manifest
dotnet tool install Goodb.LanguageServer --prerelease
```

Abra essa pasta no Zed, e não uma das subpastas: a extensão procura o manifesto na raiz dela.

Para instalá-lo globalmente (coloque `~/.dotnet/tools` no seu `PATH`):

```sh
dotnet tool install -g Goodb.LanguageServer --prerelease
```

Para compilar ou empacotar o servidor a partir de um clone do repositório, veja [Contribuir](../../contributing/index.md#building-and-packing-the-language-server-from-a-clone) (em inglês).

## 2. A extensão

O Zed a compila, o que exige o [`rustup`](https://rustup.rs). No Zed, execute **zed: install dev extension** e escolha `tooling/zed-goodbql`. Veja o [README](../../../tooling/zed-goodbql/README.md) (em inglês) dela para saber como as gramáticas são fixadas.

## 3. Veja se funciona

Abra um arquivo `.goql` e escreva um membro de um tipo que não existe:

```
entity User {
  id: Int @primary
  boss: Nobody
}
```

`Nobody` é sublinhado com a mensagem do build. Quando nada acontece, **zed: open language server logs** mostra o que o servidor escreveu, e a barra de status, por que ele não iniciou.

## Autocompletar

Enquanto um arquivo `.goql` é escrito, mesmo quando ele não faz parse, o Zed oferece o que pode estar no cursor: declarações, tipos, annotations, entidades, os membros de uma linha, os nomes em escopo, as cláusulas que podem vir em seguida, os membros que um shape, um `set` ou um `insert` ainda não tem. Em um comentário ou uma string não há nada a oferecer, e migrations ainda não têm autocompletar.

A lista abre enquanto você digita, e depois de `.`, `@` e `:`. **ctrl-space** a solicita (**editor: show completions**). No macOS, esse atalho pode estar reservado pelo sistema, que com ele troca a fonte de entrada: desligue-o em **System Settings → Keyboard → Keyboard Shortcuts → Input Sources**, ou associe **editor: show completions** a outra tecla no Zed.

Depois de `insert Order o`, o primeiro item é um corpo com todos os membros que a entidade exige, com uma parada em cada valor.

## Onde um nome é usado e o que um arquivo declara

Em arquivos `.goql`, com as teclas padrão do Zed:

| O quê | Como | macOS | Linux |
|---|---|---|---|
| Ir para a declaração | **editor: go to definition** | `f12` | `f12` |
| Mostrar o que é um nome | **editor: hover** | `cmd-k cmd-i` | `ctrl-k ctrl-i` |
| Todo uso de um nome no projeto | **editor: find all references** | `alt-shift-f12` | `alt-shift-f12` |
| Os usos no arquivo | destacados quando o cursor repousa sobre o nome | | |
| O que o arquivo declara | **outline: toggle** | `cmd-shift-o` | `ctrl-shift-o` |

As referências de um membro que vem de um `trait` ou de uma `abstract entity` são as de todas as entidades que o recebem. Nada é encontrado de um nome que nenhum arquivo declara (um tipo de valor, uma annotation, um método), dentro do SQL de um bloco `sql` ou em migrations.

O Zed monta o outline a partir da gramática de highlighting até você pedir o do servidor, que aninha os membros nas entidades e as units nos grupos. Acrescente às suas settings, ou ao `.zed/settings.json` do projeto:

```json
{ "languages": { "GoodbQL": { "document_symbols": "on" } } }
```

## O que ele não lê

O servidor não executa o MSBuild, então duas configurações de um projeto o limitam. Ambas são informadas no log dele (**zed: open language server logs**).

- `EnableDefaultGoodbItems` definido como `false` (veja [Nomes e código gerado](naming-and-generated-code.md)): o projeto lista os próprios arquivos, o que o servidor não lê, então ele não diz nada sobre esse projeto, nem diagnósticos nem cores.
- Vários `.csproj` em uma pasta: só o primeiro por nome conta para o servidor.

Ele também não lê C#: não diz nada sobre um tipo que uma annotation [`@csharp`](custom-types-and-database-features.md#tipos-próprios-em-c) nomeia e que não existe. O build diz.

## 4. Ligue as cores do servidor

O Zed não usa as cores de um language server até você pedir. Acrescente isto às suas settings, ou ao `.zed/settings.json` do projeto:

```json
{ "languages": { "GoodbQL": { "semantic_tokens": "combined" } } }
```

`combined` sobrepõe o que o servidor sabe ao highlighting da extensão: um nome que o servidor não resolve, e tudo o que não é um nome, mantém a cor que tinha. Não escolha `full`, que desliga o highlighting da extensão. Se as cores não mudarem, execute **editor: restart language server**.

Na query abaixo, `owner` é o valor de um `let` e recebe a cor de um, também em `select owner`, onde o highlighting sozinho o toma pelo alias de uma linha:

```
query longest_name() {
  from u in User
  select { longest = max(from b in Book let owner = b.owner.name; select owner) }
}
```
