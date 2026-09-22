using System.Text;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private AntdUI.Select AddGearPresetSelect(FlowLayoutPanel host)
    {
        var group = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 0, 6, 2),
            Padding = Padding.Empty,
        };
        group.Controls.Add(new Label
        {
            Text = "清单",
            ForeColor = E7Theme.Muted,
            AutoSize = false,
            Size = new Size(40, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(8, 4, 4, 0),
        });
        var select = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Size = new Size(120, 28),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark,
            BackColor = E7Theme.Raised,
            ForeColor = E7Theme.Text,
            BorderColor = Color.FromArgb(72, 65, 51),
            BorderHover = E7Theme.Gold,
            BorderActive = E7Theme.Gold,
            Margin = new Padding(0, 2, 0, 0),
        };
        foreach (var name in GearListPresets.Names)
            select.Items.Add(name);
        select.SelectedValue = GearListPresets.Current;
        select.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressGearAnalysisFilter)
                return;
            if (select.SelectedValue as string != GearListPresets.Current)
            {
                _gearAnalysisCategoryFilter = null;
                RefreshCategoryButtonStyles();
            }

            ApplyGearAnalysisFilter();
        };
        group.Controls.Add(select);
        host.Controls.Add(group);
        return select;
    }

    private AntdUI.Button CreateGearActionButton(string text)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            Size = new Size(Math.Max(96, text.Length * 16), 30),
            Radius = 8,
            Margin = new Padding(8, 2, 0, 0),
            Enabled = false,
        };
        StyleAnalysisButton(button);
        return button;
    }

    private void RememberGearWorkbench(GearBatchResult result)
    {
        try
        {
            _gearWorkbench = GearWorkbenchStore.Accept(result, GearWorkbenchStore.DefaultPath);
            _lblGearAnalysisProgress.Text = _gearWorkbench.ProgressLine(result);
            if (_gearWorkbench.SaveError != null)
                UpdateStatus("装备快照保存失败：" + _gearWorkbench.SaveError);
        }
        catch (Exception ex)
        {
            _gearWorkbench = null;
            _lblGearAnalysisProgress.Text = $"完成 {result.Rows.Count} 件，{result.Elapsed.TotalSeconds:0.0} 秒";
            UpdateStatus("装备快照对比失败：" + ex.Message);
        }
    }

    private void GearAnalysisGrid_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _gearAnalysisView.Count || e.CellStyle == null)
            return;
        var diff = _gearAnalysisView[e.RowIndex].Diff;
        if (diff == GearDiffKind.Added)
            e.CellStyle.BackColor = Color.FromArgb(24, 58, 44);
        else if (diff == GearDiffKind.Changed)
            e.CellStyle.BackColor = Color.FromArgb(58, 46, 24);
    }

    private void GearAnalysisGrid_CellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != GearMarkColumnIndex || e.RowIndex >= _gearAnalysisView.Count)
            return;
        var row = _gearAnalysisView[e.RowIndex];
        row.Mark = GearPresentation.NextMark(row.Mark);
        try
        {
            _gearWorkbench?.SetMark(row.WorkbenchKey, row.Mark);
        }
        catch (Exception ex)
        {
            UpdateStatus("处理标记保存失败：" + ex.Message);
        }

        _gearAnalysisGrid.InvalidateRow(e.RowIndex);
        if (_gearAnalysisGrid.CurrentCell?.RowIndex == e.RowIndex)
            ShowSelectedGearAnalysisDetail();
    }

    private void ExportGearAnalysisCsv()
    {
        if (!TryGetGearExportRows(out var rows))
            return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出当前筛选清单",
            FileName = "装备清单.csv",
            Filter = "CSV 清单 (*.csv)|*.csv",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            File.WriteAllText(dialog.FileName, GearReportExporter.BuildCsv(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            UpdateStatus($"已导出 {rows.Count} 件到 CSV，原始 gear.txt 没有改动");
        }
        catch (Exception ex)
        {
            UpdateStatus("导出 CSV 失败：" + ex.Message);
        }
    }

    private void ExportGearAnalysisJson()
    {
        if (!TryGetGearExportRows(out var rows) || _gearAnalysisResult == null)
            return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出当前筛选报告",
            FileName = "装备分析报告.json",
            Filter = "JSON 报告 (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            var context = new GearReportContext
            {
                SourceLabel = _gearAnalysisResult.Import.SourceLabel,
                ImportedAt = _gearAnalysisResult.Import.ImportedAt,
                SourceKey = _gearWorkbench?.SourceKey ?? string.Empty,
                Options = _gearAnalysisResult.Options,
            };
            File.WriteAllText(dialog.FileName, GearReportExporter.BuildJson(context, rows), new UTF8Encoding(false));
            UpdateStatus($"已导出 {rows.Count} 件 JSON 报告，原始 gear.txt 没有改动");
        }
        catch (Exception ex)
        {
            UpdateStatus("导出 JSON 失败：" + ex.Message);
        }
    }

    private void ShowGearLocationList()
    {
        if (!TryGetGearExportRows(out var rows))
            return;
        GearTextWindow.Show(this, "游戏内定位清单", GearReportExporter.BuildLocationList(rows));
    }

    private void ShowGearDiff()
    {
        if (_gearWorkbench == null)
        {
            UpdateStatus("请先完成一次装备分析，再查看和上次快照的差别");
            return;
        }

        GearTextWindow.Show(this, "装备快照对比", _gearWorkbench.FormatReport());
    }

    private async Task ShowBuriedGemsAsync()
    {
        if (_gearAnalysisResult == null || _gearBuriedBusy)
        {
            UpdateStatus("请先完成装备分析");
            return;
        }

        var result = _gearAnalysisResult;
        var generation = _gearAnalysisGeneration;
        _gearBuriedBusy = true;
        SetGearAnalysisBusyUi(_gearAnalysisBusy);
        UpdateStatus("正在整理未穿戴的高分和高速度装备…");
        try
        {
            var report = await Task.Run(
                () => GearVaultMiner.Build(result.Rows, result.Options, _shutdownCancellation.Token),
                _shutdownCancellation.Token);
            if (generation != _gearAnalysisGeneration || IsDisposed || Disposing)
                return;
            GearTextWindow.Show(this, "闲置极品", report.Text);
            UpdateStatus($"闲置极品 {report.Count} 件");
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                UpdateStatus("闲置整理已取消");
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                UpdateStatus("闲置整理失败：" + ex.Message);
        }
        finally
        {
            _gearBuriedBusy = false;
            if (!IsDisposed && !Disposing)
                SetGearAnalysisBusyUi(_gearAnalysisBusy);
        }
    }

    private async Task ShowGearAccountAuditAsync()
    {
        if (_gearAnalysisResult == null || _gearBuriedBusy)
        {
            UpdateStatus("请先完成装备分析");
            return;
        }

        var result = _gearAnalysisResult;
        var generation = _gearAnalysisGeneration;
        _gearBuriedBusy = true;
        SetGearAnalysisBusyUi(_gearAnalysisBusy);
        UpdateStatus("正在统计套装分布，并比较重铸和转换石收益…");
        try
        {
            var text = await Task.Run(
                () => GearAccountAudit.Build(result.Rows, result.Options),
                _shutdownCancellation.Token);
            if (generation != _gearAnalysisGeneration || IsDisposed || Disposing)
                return;
            GearTextWindow.Show(this, "库存诊断", text);
            UpdateStatus("已生成套装分布和重铸、转换石建议");
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                UpdateStatus("库存诊断已取消");
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                UpdateStatus("库存诊断失败：" + ex.Message);
        }
        finally
        {
            _gearBuriedBusy = false;
            if (!IsDisposed && !Disposing)
                SetGearAnalysisBusyUi(_gearAnalysisBusy);
        }
    }

    private async void ShowHeroGearFromDemand(DemandHeroBuild hero)
    {
        if (_heroGearSearchBusy)
            return;
        if (_gearAnalysisResult == null)
        {
            UpdateStatus("请先在装备分析页导入并完成分析，再为英雄寻找搭配");
            E7Notifications.Show(
                this,
                "请先在装备分析页导入 gear.txt 或分析本次扫描，完成评分后再回来寻找搭配。",
                "还没有装备库",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var result = _gearAnalysisResult;
        var generation = _gearAnalysisGeneration;
        _heroGearSearchBusy = true;
        UpdateStatus($"正在为 {hero.Name} 从装备库搭配…");
        try
        {
            var found = await Task.Run(() => HeroGearFinder.Search(
                hero.Code,
                hero.Name,
                hero.ComboName,
                result.Rows,
                result.Options.CriticalNecklaceMainStatRule));
            if (generation != _gearAnalysisGeneration || IsDisposed || Disposing)
                return;
            var occupied = result.Rows
                .Where(row => row.Item.IsEquipped)
                .Select(row => (row.Item.IngameEquippedId, Name: row.Item.EquippedHeroName ?? row.Item.IngameEquippedId))
                .Where(item => !string.IsNullOrWhiteSpace(item.IngameEquippedId) || !string.IsNullOrWhiteSpace(item.Name))
                .Distinct()
                .OrderBy(item => item.Name, StringComparer.CurrentCulture)
                .ToList();
            var sourceKey = _gearWorkbench?.SourceKey ?? result.Import.SourceLabel;
            HeroGearWorkshopWindow.Show(
                this,
                hero.Code,
                sourceKey,
                occupied,
                found,
                (mode, borrow) => HeroGearFinder.Search(
                    hero.Code,
                    hero.Name,
                    hero.ComboName,
                    result.Rows,
                    result.Options.CriticalNecklaceMainStatRule,
                    mode,
                    borrow));
            UpdateStatus($"{hero.Name}：{found.FeaturedCombo} {(found.Complete ? "六件齐全" : "还有空位")}");
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                UpdateStatus("搭配失败：" + ex.Message);
        }
        finally
        {
            _heroGearSearchBusy = false;
        }
    }

    private bool TryGetGearExportRows(out List<GearAnalysisRow> rows)
    {
        rows = _gearAnalysisView;
        if (_gearAnalysisResult == null)
        {
            UpdateStatus("请先完成装备分析");
            return false;
        }

        if (rows.Count == 0)
        {
            UpdateStatus("当前筛选没有可导出的装备");
            return false;
        }

        return true;
    }
}

internal static class GearTextWindow
{
    public static void Show(IWin32Window owner, string title, string text)
    {
        // 控件不接管外部指定的 Font。字体声明在窗体之前，using 结束时先释放窗体再释放字体。
        using var formFont = new Font("Microsoft YaHei UI", 9F);
        using var textFont = new Font("Consolas", 10F);
        using var form = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            Width = 880,
            Height = 640,
            MinimizeBox = false,
            MaximizeBox = true,
            BackColor = E7Theme.Background,
            ForeColor = E7Theme.Text,
            Font = formFont,
        };
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill,
            WordWrap = false,
            Font = textFont,
            BackColor = E7Theme.Surface,
            ForeColor = E7Theme.Text,
            BorderStyle = BorderStyle.None,
            Text = text,
        };
        form.Controls.Add(box);
        form.ShowDialog(owner);
    }
}
