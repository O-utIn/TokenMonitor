// WPF 与 WinForms 同时启用时，SDK 会隐式 using 两套命名空间，
// 这里统一把常用类型别名指向 WPF，避免各窗口代码出现 CS0104 歧义。
global using Button = System.Windows.Controls.Button;
global using Cursors = System.Windows.Input.Cursors;
global using Orientation = System.Windows.Controls.Orientation;
global using FontFamily = System.Windows.Media.FontFamily;
global using Image = System.Windows.Controls.Image;
global using DataObject = System.Windows.DataObject;
global using DragDropEffects = System.Windows.DragDropEffects;
global using MessageBox = System.Windows.MessageBox;
global using ColorConverter = System.Windows.Media.ColorConverter;
global using Brush = System.Windows.Media.Brush;
global using Brushes = System.Windows.Media.Brushes;
global using Color = System.Windows.Media.Color;
global using Point = System.Windows.Point;
global using MouseEventArgs = System.Windows.Input.MouseEventArgs;
global using DragEventArgs = System.Windows.DragEventArgs;
