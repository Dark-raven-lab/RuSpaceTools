using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Torch.Views;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // a string setting edited in a multi-line text box (Enter makes a new line)
    [AttributeUsage(AttributeTargets.Property)]
    public class MultilineAttribute : Attribute
    {
    }

    // Torch settings tab built from the [Display] attributes on ConfigFile. GroupName is "Tab" or "Tab/Box":
    // one TabItem per tab, consecutive settings with the same box go into one GroupBox.
    // Each setting is a "Name (?)" label with the Description as tooltip and an editor chosen by property type.
    // A last tab lists the plugin's commands.
    public class ConfigControl : UserControl
    {
        public ConfigControl()
        {
            // the labels column has the same width in every box of a tab
            var tabs = new TabControl { Margin = new Thickness(5) };
            Grid.SetIsSharedSizeScope(tabs, true);

            var settings = typeof(ConfigFile).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => new { Property = p, Display = p.GetCustomAttribute<DisplayAttribute>() })
                .Where(s => s.Display != null)
                .OrderBy(s => s.Display.Order)
                .Select(s =>
                {
                    var path = (s.Display.GroupName ?? "").Split(new[] { '/' }, 2);
                    return new { s.Property, s.Display, Tab = path[0], Box = path.Length > 1 ? path[1] : null };
                });

            foreach (var tab in settings.GroupBy(s => s.Tab))
            {
                var panel = new StackPanel { Margin = new Thickness(5) };
                Grid grid = null;
                string box = null;

                foreach (var setting in tab)
                {
                    if (grid == null || setting.Box != box)
                    {
                        box = setting.Box;
                        grid = CreateGrid();
                        if (box == null)
                        {
                            panel.Children.Add(grid);
                        }
                        else
                        {
                            panel.Children.Add(new GroupBox
                            {
                                Header = new TextBlock { Text = box, FontWeight = FontWeights.Bold },
                                Content = grid,
                                Margin = new Thickness(0, 0, 0, 5)
                            });
                        }
                    }

                    AddSetting(grid, setting.Property, setting.Display);
                }

                // no own ScrollViewer: Torch already wraps the plugin page in one, which gives an inner viewer
                // infinite height (nothing to scroll) while it still swallows the mouse wheel
                tabs.Items.Add(new TabItem { Header = tab.Key, Content = panel });
            }

            tabs.Items.Add(CreateCommandsTab());
            Content = tabs;
        }

        // The plugin's chat commands from their attributes, so the list follows the code.
        private static TabItem CreateCommandsTab()
        {
            var commands = PluginCommandModule.AllCommands();

            // own width scope: the command column fits the commands, not the settings labels of the other tabs
            var panel = new StackPanel { Margin = new Thickness(5) };
            Grid.SetIsSharedSizeScope(panel, true);
            panel.Children.Add(CreateCommandsBox("Для игроков", commands.Where(c => c.Level == MyPromoteLevel.None).Select(c => (c.Text, c.Description))));
            panel.Children.Add(CreateCommandsBox("Для админов", commands.Where(c => c.Level != MyPromoteLevel.None)
                .Select(c => (c.Text, c.Level == MyPromoteLevel.Admin ? c.Description : $"{c.Description} (уровень: {c.Level})"))));

            return new TabItem { Header = "Команды", Content = panel };
        }

        // the command is a borderless read-only text box, so it can be selected and copied
        private static GroupBox CreateCommandsBox(string header, IEnumerable<(string Command, string Description)> commands)
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Commands" });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach ((string command, string description) in commands)
            {
                int row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var name = new TextBox
                {
                    Text = command,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(5, 2, 10, 2)
                };
                var text = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 5, 3) };

                Grid.SetRow(name, row);
                Grid.SetRow(text, row);
                Grid.SetColumn(text, 1);
                grid.Children.Add(name);
                grid.Children.Add(text);
            }

            return new GroupBox
            {
                Header = new TextBlock { Text = header, FontWeight = FontWeights.Bold },
                Content = grid,
                Margin = new Thickness(0, 0, 0, 5)
            };
        }

        private static Grid CreateGrid()
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Labels" });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return grid;
        }

        private static void AddSetting(Grid grid, PropertyInfo property, DisplayAttribute display)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new TextBlock
            {
                Text = display.Name + " (?)",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 10, 0)
            };
            var editor = CreateEditor(property);

            SetToolTip(label, display.Description);
            SetToolTip(editor, display.Description);

            Grid.SetRow(label, row);
            Grid.SetRow(editor, row);
            Grid.SetColumn(editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(editor);
        }

        private static FrameworkElement CreateEditor(PropertyInfo property)
        {
            // PropertyChanged so every edit reaches the config (and the autosave) without leaving the field
            var binding = new Binding(property.Name)
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            };

            if (property.PropertyType == typeof(bool))
            {
                var checkBox = new CheckBox { Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Center };
                checkBox.SetBinding(ToggleButton.IsCheckedProperty, binding);
                return checkBox;
            }

            // strings and numbers; an unparsable number gets the red validation border and is not applied
            var textBox = new TextBox { Margin = new Thickness(5), MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
            if (property.GetCustomAttribute<MultilineAttribute>() != null)
            {
                textBox.MinWidth = 400;
                textBox.MinLines = 3;
                textBox.AcceptsReturn = true;
                textBox.TextWrapping = TextWrapping.Wrap;
                textBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            textBox.SetBinding(TextBox.TextProperty, binding);
            return textBox;
        }

        private static void SetToolTip(FrameworkElement element, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            element.ToolTip = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 450 };
            ToolTipService.SetShowDuration(element, 60000);
        }
    }
}
