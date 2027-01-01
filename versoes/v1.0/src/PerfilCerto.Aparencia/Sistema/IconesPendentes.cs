using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    /// <summary>
    /// Pedidos de ícone das docks. Na thread da tela, buscar os ícones prendia a abertura por uns 0,3 s (medido em
    /// 31/12/2026 numa cópia fora da tela). Os pedidos feitos de uma vez vão juntos para outra thread, e o mesmo ícone pedido pelas docks de duas
    /// telas é buscado uma vez só. Tudo aqui roda na thread da tela.
    /// </summary>
    sealed class IconesPendentes
    {
        readonly Dictionary<string, List<Action<ImageSource>>> esperando = new Dictionary<string, List<Action<ImageSource>>>(StringComparer.OrdinalIgnoreCase);
        readonly Action<IList<string>, Action<int, ImageSource>> buscar;
        readonly int px;
        List<string> fila = new List<string>();

        public IconesPendentes(int px) : this(px, (caminhos, pronto) => Icones.ObterEmSegundoPlano(caminhos, px, pronto, () => { })) { }

        /// <summary>Para o teste: outra busca no lugar da do Windows.</summary>
        internal IconesPendentes(int px, Action<IList<string>, Action<int, ImageSource>> buscar)
        {
            this.px = px;
            this.buscar = buscar;
        }

        /// <param name="pronto">Recebe o ícone na hora, se ele já foi buscado, ou depois. null = o Windows não tem um.</param>
        public void Pedir(string caminho, Action<ImageSource> pronto)
        {
            ImageSource img;
            if (Icones.JaBuscado(caminho, px, out img)) { pronto(img); return; }
            List<Action<ImageSource>> quem;
            if (esperando.TryGetValue(caminho, out quem)) { quem.Add(pronto); return; }
            esperando[caminho] = new List<Action<ImageSource>> { pronto };
            fila.Add(caminho);
            if (fila.Count == 1) Dispatcher.CurrentDispatcher.BeginInvoke(new Action(BuscarFila), DispatcherPriority.Normal);
        }

        void BuscarFila()
        {
            var caminhos = fila;
            fila = new List<string>();
            buscar(caminhos, (i, img) => Entregar(caminhos[i], img));
        }

        void Entregar(string caminho, ImageSource img)
        {
            List<Action<ImageSource>> quem;
            if (!esperando.Remove(caminho, out quem)) return;
            foreach (var pronto in quem) pronto(img);
        }
    }
}
