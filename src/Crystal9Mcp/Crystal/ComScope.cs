using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Crystal9Mcp.Crystal
{
    /// <summary>
    /// Rastreador determinista de RCWs (Runtime Callable Wrappers) do RDC 9.
    ///
    /// Motivo de existir: o Crystal 9 mantem o handle do .rpt (e do driver de banco)
    /// aberto enquanto QUALQUER ponteiro COM da arvore do relatorio continuar vivo.
    /// Como o CLR so libera RCW no finalizador, confiar no GC deixa o .rpt travado por
    /// tempo indeterminado - o sintoma classico e "arquivo em uso" na chamada seguinte.
    ///
    /// Armadilha central: no RDC, CADA leitura de propriedade de navegacao cria um RCW
    /// NOVO. Ou seja, 'report.Sections' chamado duas vezes devolve dois wrappers
    /// distintos, e escrever 'report.Sections[i].ReportObjects[j].Left' vaza tres
    /// ponteiros de uma vez. Por isso toda navegacao neste projeto passa por Track().
    ///
    /// A liberacao e LIFO: filhos antes dos pais, Application por ultimo.
    /// </summary>
    internal sealed class ComScope : IDisposable
    {
        private readonly List<object> _tracked = new List<object>(64);
        private bool _disposed;

        /// <summary>Registra um RCW para liberacao no fim do escopo e o devolve encadeavel.</summary>
        public T Track<T>(T comObject) where T : class
        {
            if (comObject != null && Marshal.IsComObject(comObject))
                _tracked.Add(comObject);
            return comObject;
        }

        /// <summary>Quantidade de ponteiros COM vivos no escopo (exposto no diagnostico das tools).</summary>
        public int TrackedCount { get { return _tracked.Count; } }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int count = _tracked.Count;

            // LIFO: liberar o filho antes do pai evita que o RDC reabra referencias internas.
            for (int i = _tracked.Count - 1; i >= 0; i--)
            {
                object o = _tracked[i];
                _tracked[i] = null;
                try
                {
                    // Zera a contagem de referencias deste wrapper. Equivale a
                    // FinalReleaseComObject, mas explicito conforme exigido pelo RDC 9.
                    while (Marshal.ReleaseComObject(o) > 0) { }
                }
                catch (ArgumentException) { /* nao era RCW */ }
                catch (InvalidComObjectException) { /* ja desconectado */ }
                catch (COMException) { /* servidor COM ja morreu; nada a fazer */ }
            }
            _tracked.Clear();
            long releaseMs = sw.ElapsedMilliseconds;

            // O RDC 9 tem objetos internos que so soltam o lock do .rpt no finalizador.
            // Duas passadas: a 1a enfileira finalizadores, a 2a coleta o que eles liberaram.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            Logging.Log.Debug("ComScope.Dispose: " + count + " ponteiros | release=" + releaseMs +
                              " ms | gc=" + (sw.ElapsedMilliseconds - releaseMs) + " ms");
        }
    }
}
