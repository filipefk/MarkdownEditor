using Microsoft.Windows.Storage.Pickers;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MarkdownEditor
{
    public sealed partial class JanelaPrincipal
    {
        private sealed record ConteudoExportado(string Html, string Css, string Nome, string Idioma, string[] Imagens,
            string TextoCopiar, string TextoCopiado, string IconeCopiar, string IconeCopiado);

        // Na impressão (PDF ou impressora) o documento sai sempre com as cores do tema claro, mesmo com o tema escuro ativo.
        private const string CssImpressaoClara = """
            @media print {
              :root, html[data-theme] {
                --bg: #ffffff;
                --bg-elevated: #f3f3f3;
                --paper: #ffffff;
                --paper-edge: #f3f3f3;
                --ink: #1e1e1e;
                --ink-soft: #6c6c6c;
                --teal: #267f99;
                --teal-deep: #0e639c;
                --amber: #cc7a00;
                --line: #e5e5e5;
                --border: #d4d4d4;
              }
            }
            """;

        private const string CssMenuExportar = """
            .menu-exportar {
              position: fixed;
              z-index: 1000;
              display: flex;
              flex-direction: column;
              min-width: 180px;
              padding: 4px;
              background: var(--bg-elevated);
              border: 1px solid var(--border);
              border-radius: 8px;
              box-shadow: 0 8px 24px rgba(0,0,0,0.25);
            }
            .menu-exportar[hidden] { display: none; }
            .menu-exportar button {
              background: transparent;
              border: none;
              color: var(--ink);
              font-family: var(--sans);
              font-weight: 600;
              font-size: 13px;
              text-align: left;
              padding: 8px 12px;
              border-radius: 6px;
              cursor: pointer;
            }
            .menu-exportar button:hover, .menu-exportar button:focus-visible {
              background: rgba(201,123,61,0.12);
              outline: none;
            }
            @media print { .menu-exportar { display: none !important; } }
            """;

        // Injetado no visualizador (sem alterar o HTML): o botão "Exportar / Imprimir" passa a abrir um menu com
        // "Imprimir em PDF" e "Gerar um HTML". O clique é interceptado na captura, antes do window.print() da página;
        // o botão continua no DOM porque a página controla o disabled dele. O estilo injetado é marcado para não ir
        // para o HTML exportado.
        private static readonly string ScriptMenuExportar = $$"""
            document.addEventListener('DOMContentLoaded', () => {
                const botao = document.getElementById('printBtn');
                if (!botao) return;

                const estilo = document.createElement('style');
                estilo.setAttribute('data-markdown-editor', '');
                estilo.textContent = {{Js(CssMenuExportar + CssImpressaoClara)}};
                document.head.appendChild(estilo);

                const menu = document.createElement('div');
                menu.className = 'menu-exportar';
                menu.setAttribute('role', 'menu');
                menu.hidden = true;

                const fechar = () => {
                    menu.hidden = true;
                    botao.setAttribute('aria-expanded', 'false');
                };

                const abrir = () => {
                    const area = botao.getBoundingClientRect();
                    menu.style.top = (area.bottom + 4) + 'px';
                    menu.style.right = (document.documentElement.clientWidth - area.right) + 'px';
                    menu.hidden = false;
                    botao.setAttribute('aria-expanded', 'true');
                    menu.querySelector('button').focus();
                };

                const criarItem = (id, mensagem) => {
                    const item = document.createElement('button');
                    item.type = 'button';
                    item.id = id;
                    item.setAttribute('role', 'menuitem');
                    item.addEventListener('click', () => {
                        fechar();
                        window.chrome.webview.postMessage(mensagem);
                    });
                    menu.appendChild(item);
                };

                criarItem('exportarPdfBtn', 'exportar:pdf');
                criarItem('exportarHtmlBtn', 'exportar:html');
                document.body.appendChild(menu);
                botao.setAttribute('aria-haspopup', 'menu');
                botao.setAttribute('aria-expanded', 'false');

                window.addEventListener('click', (e) => {
                    const alvo = e.target instanceof Element ? e.target : null;
                    if (alvo && alvo.closest('#printBtn')) {
                        e.preventDefault();
                        e.stopImmediatePropagation();
                        if (menu.hidden) abrir(); else fechar();
                        return;
                    }
                    if (!menu.hidden && !(alvo && menu.contains(alvo))) fechar();
                }, true);

                window.addEventListener('keydown', (e) => {
                    if (e.key !== 'Escape' || menu.hidden) return;
                    fechar();
                    botao.focus();
                }, true);

                window.addEventListener('resize', fechar);
                window.addEventListener('blur', fechar);
            });
            """;

        // Copia o conteúdo exibido: as imagens servidas pelo host arquivo.local viram marcadores (o C# as embute),
        // os <script> do Markdown são removidos (na prévia o innerHTML nunca os executou) e os botões de copiar
        // voltam ao estado inicial.
        private const string ScriptExportarPrevia = """
            (() => {
                const clone = content.cloneNode(true);
                clone.querySelectorAll('script').forEach((script) => script.remove());
                const imagens = [];
                clone.querySelectorAll('img[src]').forEach((img) => {
                    if (!img.src.startsWith('https://arquivo.local/')) return;
                    const original = img.src;
                    img.setAttribute('src', '__IMAGEM_' + imagens.length + '__');
                    imagens.push(original);
                });
                clone.querySelectorAll('.code-copy-btn').forEach((botao) => {
                    botao.classList.remove('copied');
                    botao.innerHTML = COPY_ICON;
                    botao.title = codeCopyTexts.copy;
                    botao.setAttribute('aria-label', codeCopyTexts.copy);
                });
                return {
                    html: clone.outerHTML,
                    css: [...document.querySelectorAll('head style:not([data-markdown-editor])')].map((s) => s.textContent).join('\n'),
                    nome: filenameEl.textContent || '',
                    idioma: document.documentElement.lang || '',
                    imagens,
                    textoCopiar: codeCopyTexts.copy,
                    textoCopiado: codeCopyTexts.copied,
                    iconeCopiar: COPY_ICON,
                    iconeCopiado: COPIED_ICON
                };
            })();
            """;

        // Script do HTML exportado: só os botões de copiar dos blocos de código.
        private const string ScriptCopiarCodigoExportado = """
            document.addEventListener('click', (e) => {
                const botao = e.target instanceof Element ? e.target.closest('.code-copy-btn') : null;
                if (!botao) return;
                e.preventDefault();
                const pre = botao.parentElement.querySelector('pre');
                if (!pre) return;
                const texto = (pre.querySelector('code') || pre).textContent.replace(/\n$/, '');
                const copiar = navigator.clipboard && window.isSecureContext
                    ? navigator.clipboard.writeText(texto)
                    : new Promise((concluir, falhar) => {
                        const area = document.createElement('textarea');
                        area.value = texto;
                        area.style.position = 'fixed';
                        area.style.opacity = '0';
                        document.body.appendChild(area);
                        area.select();
                        const copiado = document.execCommand('copy');
                        area.remove();
                        if (copiado) concluir(); else falhar();
                    });
                const definir = (copiado) => {
                    botao.classList.toggle('copied', copiado);
                    botao.innerHTML = copiado ? textos.iconeCopiado : textos.iconeCopiar;
                    botao.title = copiado ? textos.copiado : textos.copiar;
                    botao.setAttribute('aria-label', botao.title);
                };
                copiar.then(() => {
                    definir(true);
                    clearTimeout(botao.temporizador);
                    botao.temporizador = setTimeout(() => definir(false), 1500);
                }).catch(() => {});
            });
            """;

        private async Task ExportarPdfAsync()
        {
            if (!_previewPronto)
                return;

            await AtualizarPreviaAsync();

            var caminho = await EscolherDestinoExportacaoAsync(Textos.Obter("ExportarPdfTitulo"), ".pdf", Textos.Obter("TipoPdf"), [".pdf"]);
            if (caminho == null)
                return;

            bool gerado;
            try
            {
                var preview = wvwPreview.CoreWebView2;
                var configuracoes = preview.Environment.CreatePrintSettings();
                configuracoes.ShouldPrintBackgrounds = true;
                configuracoes.ShouldPrintHeaderAndFooter = false;
                gerado = await preview.PrintToPdfAsync(caminho, configuracoes);
            }
            catch (Exception ex)
            {
                await AvisarAsync(Textos.Formatar("ErroExportar", ex.Message));
                return;
            }

            if (!gerado)
            {
                await AvisarAsync(Textos.Formatar("ErroExportar", caminho));
                return;
            }

            await OferecerAbrirExportadoAsync(caminho);
        }

        private async Task ExportarHtmlAsync()
        {
            if (!_previewPronto)
                return;

            await AtualizarPreviaAsync();

            ConteudoExportado? conteudo;
            try
            {
                var resultado = await wvwPreview.ExecuteScriptAsync(ScriptExportarPrevia);
                conteudo = JsonSerializer.Deserialize<ConteudoExportado>(resultado, OpcoesJson);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                await AvisarAsync(Textos.Formatar("ErroExportar", ex.Message));
                return;
            }

            if (conteudo == null)
                return;

            var caminho = await EscolherDestinoExportacaoAsync(Textos.Obter("ExportarHtmlTitulo"), ".html", Textos.Obter("TipoHtml"), [".html", ".htm"]);
            if (caminho == null)
                return;

            var html = await MontarHtmlExportadoAsync(conteudo);
            if (await GravarArquivoAsync(caminho, html, CodificacaoPadrao))
                await OferecerAbrirExportadoAsync(caminho);
        }

        private static async Task<string> MontarHtmlExportadoAsync(ConteudoExportado conteudo)
        {
            var artigo = new StringBuilder(conteudo.Html);
            for (var i = 0; i < conteudo.Imagens.Length; i++)
                artigo.Replace($"__IMAGEM_{i}__", WebUtility.HtmlEncode(await ImagemEmbutidaAsync(conteudo.Imagens[i])));

            var textos = new Dictionary<string, string>
            {
                ["copiar"] = conteudo.TextoCopiar,
                ["copiado"] = conteudo.TextoCopiado,
                ["iconeCopiar"] = conteudo.IconeCopiar,
                ["iconeCopiado"] = conteudo.IconeCopiado
            };
            var titulo = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(conteudo.Nome) ? NomeAplicativo : conteudo.Nome);
            var idioma = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(conteudo.Idioma) ? Textos.IdiomaAtual : conteudo.Idioma);

            return $$"""
                <!DOCTYPE html>
                <html lang="{{idioma}}">
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <meta name="generator" content="{{NomeAplicativo}}">
                <title>{{titulo}}</title>
                <style>
                {{conteudo.Css}}
                {{CssImpressaoClara}}
                </style>
                </head>
                <body>
                <div class="stage">
                <div class="paper-wrap visible">
                <div class="paper">
                {{artigo}}
                </div>
                </div>
                </div>
                <script>
                const textos = {{Js(textos)}};
                {{ScriptCopiarCodigoExportado}}
                </script>
                </body>
                </html>
                """;
        }

        // Imagem local servida pelo host arquivo.local → data: URI. Se não puder ser lida, fica o file:/// do caminho.
        private static async Task<string> ImagemEmbutidaAsync(string endereco)
        {
            var caminho = CaminhoDaImagem(endereco);
            if (caminho == null)
                return endereco;

            if (!TiposImagem.TryGetValue(Path.GetExtension(caminho), out var tipo))
                return new Uri(caminho).AbsoluteUri;

            try
            {
                var bytes = await File.ReadAllBytesAsync(caminho);
                return $"data:{tipo};base64,{Convert.ToBase64String(bytes)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new Uri(caminho).AbsoluteUri;
            }
        }

        private async Task<string?> EscolherDestinoExportacaoAsync(string titulo, string extensao, string tipo, IList<string> extensoes)
        {
            var seletor = new FileSavePicker(AppWindow.Id)
            {
                Title = titulo,
                SuggestedFileName = _arquivoAtual != null ? Path.GetFileNameWithoutExtension(_arquivoAtual) : Textos.Obter("SemTitulo"),
                DefaultFileExtension = extensao,
                ShowOverwritePrompt = true,
                SuggestedFolder = PastaInicialSalvar()
            };
            seletor.FileTypeChoices.Add(tipo, extensoes);

            var resultado = await seletor.PickSaveFileAsync();
            return resultado == null || string.IsNullOrEmpty(resultado.Path) ? null : resultado.Path;
        }

        private async Task OferecerAbrirExportadoAsync(string caminho)
        {
            if (await PerguntarSimNaoAsync(Textos.Formatar("ExportadoAbrir", caminho)))
                await AbrirComShellAsync(caminho);
        }
    }
}
