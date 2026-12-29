using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MultiViewStudio.Models;
using MultiViewStudio.Services;

namespace MultiViewStudio.Windows;

public partial class PresetManagerWindow : Window
{
    private readonly List<PresetProfile> _presets;
    public PresetProfile? SelectedPreset { get; private set; }

    public PresetManagerWindow(List<PresetProfile> presets, PresetProfile activePreset)
    {
        InitializeComponent();
        _presets = presets;
        RefreshList(activePreset);
    }

    private void RefreshList(PresetProfile? select)
    {
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = _presets;
        PresetList.SelectedItem = select ?? _presets.FirstOrDefault();
    }

    private void PresetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetList.SelectedItem is PresetProfile p)
        {
            SelectedPreset = p;
            PresetNameInput.Text = p.Name;
        }
    }

    private void AddNew_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetNameInput.Text.Trim();
        if (string.IsNullOrEmpty(name) || _presets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            name = $"새 프리셋 {_presets.Count + 1}";

        var p = new PresetProfile { Name = name, Layout = LayoutMode.Grid3x3 };
        p.EnsureNineSlots();
        _presets.Add(p);
        PresetService.SavePresets(_presets);
        RefreshList(p);
    }

    private string MakeUniqueName(string baseName, PresetProfile? exclude = null)
    {
        var trimmed = string.IsNullOrWhiteSpace(baseName) ? $"프리셋 {_presets.Count + 1}" : baseName.Trim();
        if (!_presets.Any(p => !ReferenceEquals(p, exclude) && p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            return trimmed;
        int n = 2;
        while (_presets.Any(p => !ReferenceEquals(p, exclude) && p.Name.Equals($"{trimmed} ({n})", StringComparison.OrdinalIgnoreCase)))
            n++;
        return $"{trimmed} ({n})";
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not PresetProfile src) return;
        var clone = new PresetProfile
        {
            Name = MakeUniqueName($"{src.Name} (복사본)"),
            Layout = src.Layout,
            Slots = src.Slots.Select(s => s.Clone()).ToList()
        };
        clone.EnsureNineSlots();
        _presets.Add(clone);
        PresetService.SavePresets(_presets);
        RefreshList(clone);
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not PresetProfile p) return;
        var newName = PresetNameInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(newName)) return;
        if (_presets.Any(other => !ReferenceEquals(other, p) && other.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(L10n.T($"'{newName}' 이름의 프리셋이 이미 존재합니다.", $"A preset named '{newName}' already exists."),
                L10n.T("프리셋 관리", "Preset Manager"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        p.Name = newName;
        PresetService.SavePresets(_presets);
        RefreshList(p);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_presets.Count <= 1)
        {
            MessageBox.Show("최소 1개의 프리셋은 유지해야 합니다.", "프리셋 관리", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (PresetList.SelectedItem is not PresetProfile p) return;
        if (MessageBox.Show($"'{p.Name}' 프리셋을 삭제하시겠습니까?", "프리셋 삭제", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _presets.Remove(p);
        PresetService.SavePresets(_presets);
        RefreshList(_presets.FirstOrDefault());
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not PresetProfile p) return;
        var invalid = Path.GetInvalidFileNameChars();
        var safeFileName = new string(p.Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safeFileName)) safeFileName = "preset";

        var dlg = new SaveFileDialog
        {
            Title = L10n.T("프리셋 JSON 내보내기", "Export Preset JSON"),
            Filter = "JSON 파일|*.json",
            FileName = $"{safeFileName}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                // Strip sensitive SRT passphrases and mask URL credentials when exporting shareable JSON
                var exportCopy = new PresetProfile
                {
                    Name = p.Name,
                    Layout = p.Layout,
                    Slots = p.Slots.Select(s =>
                    {
                        var c = s.Clone();
                        c.SrtPassphrase = string.Empty;
                        c.Url = SecretProtector.SanitizeUrlForLogs(c.Url);
                        return c;
                    }).ToList()
                };
                File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(exportCopy, PresetService.JsonOpts));
                MessageBox.Show(
                    L10n.T("프리셋을 JSON으로 내보냈습니다. (보안을 위해 SRT Passphrase 및 URL 인증정보는 제외되었습니다.)",
                           "Preset exported to JSON (SRT passphrases & URL secrets stripped for safety)."),
                    L10n.T("내보내기 완료", "Export Complete"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"JSON 내보내기 실패: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void ImportJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = L10n.T("프리셋 JSON 불러오기", "Import Preset JSON"),
            Filter = "JSON 파일|*.json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var json = File.ReadAllText(dlg.FileName);
                var imported = JsonSerializer.Deserialize<PresetProfile>(json, PresetService.JsonOpts);
                if (imported != null)
                {
                    imported.EnsureNineSlots();
                    foreach (var s in imported.Slots)
                    {
                        if (!string.IsNullOrEmpty(s.SrtPassphrase) && !SecretProtector.IsProtected(s.SrtPassphrase))
                            s.SrtPassphrase = SecretProtector.Protect(s.SrtPassphrase);
                    }
                    imported.Name = MakeUniqueName(imported.Name);
                    _presets.Add(imported);
                    PresetService.SavePresets(_presets);
                    RefreshList(imported);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"JSON 불러오기 실패: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
