using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    // Dicas e menus no tema da barra (estilos aplicados ao app inteiro)
    partial class ShellMac
    {
        // Dicas (tooltips) e menus no mesmo tema escuro/claro da barra e do dock
        void AplicarEstilos()
        {
            var res = Application.Current.Resources;
            var dica = new Style(typeof(ToolTip));
            dica.Setters.Add(new Setter(Control.BackgroundProperty, tema.FundoMenu));
            dica.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            dica.Setters.Add(new Setter(Control.BorderBrushProperty, tema.Borda));
            dica.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            dica.Setters.Add(new Setter(Control.FontFamilyProperty, Estilo.Fonte));
            dica.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            dica.Setters.Add(new Setter(ToolTip.HasDropShadowProperty, false));
            res[typeof(ToolTip)] = dica;

            var menu = new Style(typeof(ContextMenu));
            menu.Setters.Add(new Setter(Control.BackgroundProperty, tema.FundoMenu));
            menu.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            menu.Setters.Add(new Setter(Control.BorderBrushProperty, tema.Borda));
            menu.Setters.Add(new Setter(Control.FontFamilyProperty, Estilo.Fonte));
            menu.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            menu.Setters.Add(new Setter(ContextMenu.HasDropShadowProperty, false));
            // Molde proprio: sem a faixa clara de icones do menu padrao do Windows
            var molde = new ControlTemplate(typeof(ContextMenu));
            var borda = new FrameworkElementFactory(typeof(Border));
            borda.SetValue(Border.BackgroundProperty, tema.FundoMenu);
            borda.SetValue(Border.BorderBrushProperty, tema.Borda);
            borda.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            borda.SetValue(Border.PaddingProperty, new Thickness(5));
            borda.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            borda.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            molde.VisualTree = borda;
            menu.Setters.Add(new Setter(Control.TemplateProperty, molde));
            res[typeof(ContextMenu)] = menu;

            var item = new Style(typeof(MenuItem));
            item.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            item.Setters.Add(new Setter(Control.TemplateProperty, MoldeItemMenu()));
            res[typeof(MenuItem)] = item;

            var sep = new Style(typeof(Separator));
            var moldeSep = new ControlTemplate(typeof(Separator));
            var linha = new FrameworkElementFactory(typeof(Border));
            linha.SetValue(FrameworkElement.HeightProperty, 1.0);
            linha.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 4, 10, 4));
            linha.SetValue(Border.BackgroundProperty, tema.Borda);
            moldeSep.VisualTree = linha;
            sep.Setters.Add(new Setter(Control.TemplateProperty, moldeSep));
            res[MenuItem.SeparatorStyleKey] = sep;
        }

        // Item de menu no estilo do Mac: destaque azul arredondado, atalho em cinza a direita e submenu
        ControlTemplate MoldeItemMenu()
        {
            var molde = new ControlTemplate(typeof(MenuItem));
            var fundo = new FrameworkElementFactory(typeof(Border), "fundo");
            fundo.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fundo.SetValue(Border.PaddingProperty, new Thickness(10, 5, 10, 5));
            fundo.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            fundo.SetValue(FrameworkElement.MinWidthProperty, 190.0);

            // DockPanel: icone a esquerda, seta e atalho a direita, titulo no meio
            var grade = new FrameworkElementFactory(typeof(DockPanel));

            var icone = new FrameworkElementFactory(typeof(ContentPresenter));
            icone.SetValue(ContentPresenter.ContentSourceProperty, "Icon");
            icone.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            icone.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icone.SetValue(DockPanel.DockProperty, Dock.Left);
            grade.AppendChild(icone);

            var titulo = new FrameworkElementFactory(typeof(ContentPresenter));
            titulo.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            titulo.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            titulo.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var atalho = new FrameworkElementFactory(typeof(TextBlock), "atalho");
            atalho.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("InputGestureText") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            atalho.SetValue(TextBlock.ForegroundProperty, tema.TextoFraco);
            atalho.SetValue(FrameworkElement.MarginProperty, new Thickness(24, 0, 0, 0));
            atalho.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            atalho.SetValue(DockPanel.DockProperty, Dock.Right);

            var seta = new FrameworkElementFactory(typeof(TextBlock), "seta");
            seta.SetValue(TextBlock.TextProperty, "\u203A");
            seta.SetValue(TextBlock.FontSizeProperty, 15.0);
            seta.SetValue(FrameworkElement.MarginProperty, new Thickness(16, -2, 0, 0));
            seta.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            seta.SetValue(DockPanel.DockProperty, Dock.Right);
            grade.AppendChild(seta);
            grade.AppendChild(atalho);

            var sub = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup), "sub");
            sub.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, PlacementMode.Right);
            sub.SetValue(System.Windows.Controls.Primitives.Popup.AllowsTransparencyProperty, true);
            sub.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty,
                new System.Windows.Data.Binding("IsSubmenuOpen") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var subBorda = new FrameworkElementFactory(typeof(Border));
            subBorda.SetValue(Border.BackgroundProperty, tema.FundoMenu);
            subBorda.SetValue(Border.BorderBrushProperty, tema.Borda);
            subBorda.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            subBorda.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            subBorda.SetValue(Border.PaddingProperty, new Thickness(5));
            subBorda.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            sub.AppendChild(subBorda);
            sub.SetValue(DockPanel.DockProperty, Dock.Right);
            grade.AppendChild(sub);
            grade.AppendChild(titulo);

            fundo.AppendChild(grade);
            molde.VisualTree = fundo;

            var realce = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            realce.Setters.Add(new Setter(Border.BackgroundProperty, tema.Selecao, "fundo"));
            realce.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            realce.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White, "atalho"));
            molde.Triggers.Add(realce);
            var temItens = new Trigger { Property = ItemsControl.HasItemsProperty, Value = true };
            temItens.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "seta"));
            molde.Triggers.Add(temItens);
            var desligado = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            desligado.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
            molde.Triggers.Add(desligado);
            return molde;
        }
    }
}
