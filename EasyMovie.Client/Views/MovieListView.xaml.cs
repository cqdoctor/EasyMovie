using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyMovie.Client.Converters;
using EasyMovie.Client.Helpers;
using MaterialDesignThemes.Wpf;
using EasyMovie.Core.Enums;
using EasyMovie.Core.Helpers;
using EasyMovie.Core.Interfaces;
using EasyMovie.Core.Models;
using EasyMovie.Core.Services;
using EasyMovie.Data;
using Microsoft.EntityFrameworkCore;
using System.Windows.Media.Imaging;
using EasyMovie.Data.Repositories;
using EasyMovie.Tools.ImportExport;
using EasyMovie.Tools.MovieApi;
using Microsoft.Extensions.DependencyInjection;
using EasyMovie.Client.Controls;

using Serilog;

namespace EasyMovie.Client.Views;

public partial class MovieListView : UserControl
{
    private readonly MovieDbContext _context;
    private readonly IMovieService _movieService;
    private readonly ICategoryService _categoryService;
    private readonly ITagService _tagService;
    private readonly IRecommendationService _recommendationService;
    private readonly CollectionService _collectionService;
    private readonly MainWindow? _mainWindow;
    private readonly MovieFilterState _filterState = new();

    private bool _isFirstLoad = true;
    private bool _isPopulatingFilter; // 填充分类下拉框时屏蔽 Filter_Changed，避免多余查询
    private readonly System.Windows.Threading.DispatcherTimer _searchDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _isSearching;
    private bool _quickFilterFavorites;
    private bool _quickFilterWatchlist;
    private bool _isFetchingAll; // 批量抓取期间跳过可见性触发的列表刷新，避免与 _context 并发

    public MovieListView(MainWindow? mainWindow = null)
    {
        InitializeComponent();
        _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
        _mainWindow = mainWindow;
        // 优先从 DI 容器解析 DbContext（与全项目 DI 方向一致）；DI 不可用时回退手工创建，行为等价
        _context = App.Services?.GetService<MovieDbContext>() ?? DbHelper.CreateContext();
        var movieRepo = new MovieRepository(_context);
        var categoryRepo = new CategoryRepository(_context);
        var tagRepo = new TagRepository(_context);
        _movieService = new MovieService(movieRepo, tagRepo);
        _categoryService = new CategoryService(categoryRepo);
        _tagService = new TagService(tagRepo);
        _recommendationService = new RecommendationService(movieRepo);
        _collectionService = new CollectionService(_context);
        Loaded += async (s, e) =>
        {
            // 确保数据库已在后台完成初始化（schema 迁移等），避免首次查询表不存在
            await DbHelper.WarmupAsync();
            if (_isFirstLoad)
            {
                _isFirstLoad = false;
                UpdateViewButtons();
                // 先快速显示第一页，让用户立即看到内容
                await LoadMoviesAsync();
                PreMeasureExpander();
                // 后台执行耗时数据初始化（搜索索引、分类筛选等）
                _ = LoadDataAsync();
            }
            else
            {
                await LoadMoviesAsync();
            }
        };
        // 每次进入页面刷新当前列表（PreWarm 预热后 Loaded 只触发一次，看完电影/改状态/加片后回来自动更新）
        // 必须推迟到首帧之后：SQLite 的 async 是假的（同步执行），直接在这里刷会把列表查询压在
        // UI 线程上，实测让"点导航到出画面"多等 1.3 秒。见 UiDefer 注释。
        IsVisibleChanged += (s, e) =>
        {
            if (IsVisible && !_isFirstLoad && !_isFetchingAll)
                EasyMovie.Client.Helpers.UiDefer.AfterFirstFrame(() => _ = RefreshMoviesAsync());
        };
    }

    private async Task RefreshMoviesAsync()
    {
        try { await LoadMoviesAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"MovieList refresh error: {ex.Message}"); }
    }

    private void PreMeasureExpander()
    {
        AdvancedFilterPanel.IsExpanded = true;
        AdvancedFilterPanel.UpdateLayout();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            AdvancedFilterPanel.IsExpanded = false;
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task LoadDataAsync()
    {
        try
        {
            // 引导数据（分类、搜索索引补全、筛选选项）统一由 MovieBootstrapService 准备：
            // 窄投影 + 桩实体写入，全程不读取 PosterData。不要改回 _movieService.GetAllAsync()。
            var bootstrap = await new MovieBootstrapService(_context).BootstrapAsync();

            PopulateCategoryFilter(bootstrap.CategoriesWithMovies, bootstrap.HasUncategorized);
            PopulateBatchCategoryCombo(bootstrap.AllCategories);
            PopulateFilterOptions(bootstrap.FilterOptions);
        }
        catch (Exception ex) { AppMessageBox.ShowError(LanguageManager.GetString("Msg_LoadFailed") + ex.Message); }
    }

    // 原 RebuildSearchIndexBatchAsync / AutoAssignCountryCategoriesBatchAsync 已下沉到
    // EasyMovie.Data.MovieBootstrapService：改用窄投影 + 桩实体单列更新，全程不读取
    // PosterData。原实现每次窗口 Loaded 都把全库海报读进内存，只为填几个下拉框
    // （实测 290 部 165 ms / 25.62 MB，2000 部 1522 ms / 176 MB）。
    // 语义由 Tests/Core.Tests/MovieBootstrapTests.cs 的 Oracle（优化前全量实现）逐字段守护。
    //
    // 原 IsValidCategoryName 与 JunkCategoryNames 已抽到
    // EasyMovie.Core.Helpers.CategoryNameValidator（行为逐字节一致），
    // 以便纳入单元测试保护。行为由 Tests/Core.Tests/CategoryNameValidatorTests.cs 锁定。

    private void PopulateCategoryFilter(List<Category> categories, bool hasUncategorized = true)
    {
        _isPopulatingFilter = true;
        try
        {
            CategoryFilter.Items.Clear();
            CategoryFilter.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_AllCategories") });
            if (hasUncategorized)
                CategoryFilter.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_Uncategorized"), Tag = -1 });
            foreach (var cat in categories) CategoryFilter.Items.Add(new ComboBoxItem { Content = cat.Name, Tag = cat.Id });
            CategoryFilter.SelectedIndex = 0;
        }
        finally
        {
            _isPopulatingFilter = false;
        }
    }

    /// <summary>刷新分类筛选下拉框：只显示有电影关联的分类，保持当前选中项</summary>
    private async Task RefreshCategoryFilterAsync()
    {
        var allCats = await _categoryService.GetAllAsync();
        // 一次性查询所有被电影引用的分类 ID，避免逐个 GetMovieCountAsync 的 N 次查询
        var usedCategoryIds = await _context.Movies
            .Where(m => m.CategoryId.HasValue)
            .Select(m => m.CategoryId!.Value)
            .Distinct()
            .ToListAsync();
        var catsWithMovies = allCats.Where(c => usedCategoryIds.Contains(c.Id)).ToList();
        // 是否存在未分类电影
        bool hasUncategorized = await _context.Movies.AnyAsync(m => !m.CategoryId.HasValue);

        // 记录当前选中项
        int? selectedCategoryId = null;
        if (CategoryFilter.SelectedItem is ComboBoxItem ci && ci.Tag is int cid) selectedCategoryId = cid;

        PopulateCategoryFilter(catsWithMovies, hasUncategorized);
        PopulateBatchCategoryCombo(allCats); // 批量操作保留全部分类（可分配到任意分类）

        // 恢复选中项；若已不在列表中（无电影）则回退到"全部分类"
        if (selectedCategoryId.HasValue)
        {
            for (int i = 0; i < CategoryFilter.Items.Count; i++)
            {
                if (CategoryFilter.Items[i] is ComboBoxItem item && item.Tag is int tid && tid == selectedCategoryId.Value)
                {
                    CategoryFilter.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    // 原 PopulateYearFilter 已并入 PopulateFilterOptions：年份选项改由
    // MovieBootstrapService 派生（可单元测试），View 只负责把值塞进 ComboBox。

    public async Task RefreshCurrentPageAsync()
    {
        await LoadMoviesAsync();
    }

    private async Task LoadMoviesAsync()
    {
        CaptureFilterValues();
        var f = _filterState.FilterValues;
        var effectiveStatus = MovieQueryBuilder.ResolveStatus(f.Status, f.QuickFilterWatchlist);
        // 是否连海报 BLOB 一起查：**表格视图不需要**——它的列里只有文字，海报只由卡片/海报墙
        // 用 PosterImageBehavior 从磁盘缓存（Posters/{id}.jpg）渲染。
        // 而 SearchAsync 的 includePosterData 默认是 true，一页 50 行 = 约 5MB BLOB，
        // 实测这就是"切到电影库要等 1 秒多"的主因（推掉可见性刷新后仍剩 1368ms 的根子）。
        // 卡片/海报墙必须保留 true：它们的"无海报占位"用 PosterData==null 判定，
        // 传 false 会让占位图标盖在真实海报上。
        var needPosterBytes = _filterState.ViewMode is ViewMode.Card or ViewMode.Poster;
        var (movies, total) = await _movieService.SearchAsync(
            f.Keyword, f.CategoryId, null,
            MovieQueryBuilder.ResolveYear(f.YearFrom, f.DropdownYear),
            MovieQueryBuilder.ResolveYear(f.YearTo, f.DropdownYear),
            f.RatingMin, f.RatingMax, effectiveStatus,
            f.Countries, f.Languages, f.RuntimeMin, f.RuntimeMax, f.Directors,
            f.SortBy, f.SortDesc, _filterState.CurrentPage, _filterState.PageSize,
            MovieQueryBuilder.ResolveFavorites(f.QuickFilterFavorites),
            includePosterData: needPosterBytes);
        _filterState.TotalCount = total;
        var hasMovies = movies.Any();

        // 结果集灌入哪个容器 + 五个容器的显隐：**纯决策全部在 Core 侧算好**（B2 切片4），
        // 由 MovieListRenderPlanTests 锁定（含 Collection 的两处怪异行为）；这里只做 WPF 控件赋值。
        switch (MovieListRenderPlan.ResolveItemsTarget(_filterState.ViewMode))
        {
            case MovieListItemsTarget.CardList: RenderCardView(movies); break;
            case MovieListItemsTarget.PosterWall: PosterWall.ItemsSource = movies; break;
            default: MovieDataGrid.ItemsSource = movies; break;
        }

        var vis = MovieListRenderPlan.ResolveVisibility(_filterState.ViewMode, hasMovies);
        MovieDataGrid.Visibility = Vis(vis.Table);
        CardList.Visibility = Vis(vis.Card);
        PosterWall.Visibility = Vis(vis.Poster);
        CollectionScrollViewer.Visibility = Vis(vis.Collection);
        EmptyLabel.Visibility = Vis(vis.Empty);

        PageInfo.Text = string.Format(LanguageManager.GetString("Msg_PageInfo"), total, _filterState.CurrentPage, _filterState.DisplayTotalPages);
        PrevPageBtn.IsEnabled = _filterState.CanGoPrev;
        FirstPageBtn.IsEnabled = _filterState.CanGoPrev;
        NextPageBtn.IsEnabled = _filterState.CanGoNext;
        LastPageBtn.IsEnabled = _filterState.CanGoNext;

        if (_filterState.ViewMode == ViewMode.Poster) PosterWall.ScrollIntoView(PosterWall.Items[0]);
        else if ((_filterState.ViewMode == ViewMode.Card) && CardList.Items.Count > 0) CardList.ScrollIntoView(CardList.Items[0]);
        else if (MovieDataGrid.Items.Count > 0) MovieDataGrid.ScrollIntoView(MovieDataGrid.Items[0]);

        if (_isFirstLoad && hasMovies)
        {
            _isFirstLoad = false;
            if (_filterState.ViewMode != ViewMode.Card && _filterState.ViewMode != ViewMode.Poster && MovieDataGrid.Items.Count > 0)
            {
                MovieDataGrid.SelectedIndex = 0;
                if (MovieDataGrid.Items[0] is Movie firstMovie)
                    _mainWindow?.ShowMovieDetail(firstMovie);
            }
            else if (movies.Count > 0)
                _mainWindow?.ShowMovieDetail(movies[0]);
        }
    }

    /// <summary>bool → WPF Visibility。配合 <see cref="MovieListVisibility"/> 使用：Core 侧不能引用 WPF 类型，只能返回 bool。</summary>
    private static System.Windows.Visibility Vis(bool visible)
        => visible ? Visibility.Visible : Visibility.Collapsed;

    // 筛选值读取的**唯一权威实现**是 CaptureFilterValues()：把控件值刷进
    // _filterState.FilterValues（EasyMovie.Core.Models.MovieFilterValues）。
    // 下面的 Get* 方法与 LoadMoviesAsync 全部委派到它，杜绝第二份副本
    // （历史上有过 4~6 份各自漂移的副本，是真实 bug 来源）。
    // 解析逻辑全部在 EasyMovie.Core.Helpers.MovieQueryBuilder（纯函数，单测锁定），这里只做控件读取。
    //
    // 已修复（2026-09-08，#3）：保存筛选方案原先内联的第二份控件读取已删除，
    // 改为先调用 CaptureFilterValues() 刷新快照，再用纯函数 SavedFilterMapper.FromFilterValues
    // 映射，与查询路径共用同一语义（剔除 "_all" 哨兵、空列表置 null、关键词归一化）。
    // 载入侧用 SavedFilterMapper.NormalizeLegacy 清洗历史数据，保证老方案行为一致。

    private void CaptureFilterValues()
    {
        var f = _filterState.FilterValues;
        f.Keyword = MovieQueryBuilder.NormalizeKeyword(SearchBox.Text);
        f.CategoryId = CategoryFilter.SelectedItem is ComboBoxItem ci ? MovieQueryBuilder.ParseIdTag(ci.Tag) : null;
        f.Status = StatusFilter.SelectedItem is ComboBoxItem si ? MovieQueryBuilder.ParseStatusTag(si.Tag) : null;
        f.DropdownYear = YearFilter.SelectedItem is ComboBoxItem yi ? MovieQueryBuilder.ParseIdTag(yi.Tag) : null;
        (f.SortBy, f.SortDesc) = MovieQueryBuilder.ParseSortTag(SortFilter.SelectedItem is ComboBoxItem sti ? sti.Tag : null);

        f.YearFrom = MovieQueryBuilder.LowerBound(YearRangeSlider.LowerValue, YearRangeSlider.Minimum);
        f.YearTo = MovieQueryBuilder.UpperBound(YearRangeSlider.UpperValue, YearRangeSlider.Maximum);
        f.RatingMin = MovieQueryBuilder.LowerBound(RatingRangeSlider.LowerValue, RatingRangeSlider.Minimum);
        f.RatingMax = MovieQueryBuilder.UpperBound(RatingRangeSlider.UpperValue, RatingRangeSlider.Maximum);
        f.RuntimeMin = MovieQueryBuilder.LowerBound(RuntimeRangeSlider.LowerValue, RuntimeRangeSlider.Minimum);
        f.RuntimeMax = MovieQueryBuilder.UpperBound(RuntimeRangeSlider.UpperValue, RuntimeRangeSlider.Maximum);

        f.Countries = GetMultiSelectValues(CountryFilter);
        f.Languages = GetMultiSelectValues(LanguageFilter);
        f.Directors = GetMultiSelectValues(DirectorFilter);

        f.QuickFilterFavorites = _quickFilterFavorites;
        f.QuickFilterWatchlist = _quickFilterWatchlist;
    }

    private (string? keyword, int? categoryId, WatchStatus? status) GetFilterValues()
    {
        CaptureFilterValues();
        var f = _filterState.FilterValues;
        return (f.Keyword, f.CategoryId, f.Status);
    }

    private int? GetYearFilter()
    {
        CaptureFilterValues();
        return _filterState.FilterValues.DropdownYear;
    }

    private (string? sortBy, bool sortDesc) GetSortInfo()
    {
        CaptureFilterValues();
        var f = _filterState.FilterValues;
        return (f.SortBy, f.SortDesc);
    }

    private static List<string>? GetMultiSelectValues(System.Windows.Controls.ListBox listBox)
        => MovieQueryBuilder.NormalizeMultiSelect(
            listBox.SelectedItems.Cast<ComboBoxItem>().Select(ci => ci.Tag));

    /// <summary>
    /// 填充年份/国家/语言/导演下拉框与范围滑块。
    /// 数据由 MovieBootstrapService.BuildFilterOptions 派生（纯数据，可单元测试），
    /// 这里只做 WPF 控件赋值。
    /// </summary>
    private void PopulateFilterOptions(MovieFilterOptions o)
    {
        // 年份
        YearFilter.Items.Clear();
        YearFilter.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_AllYears") });
        foreach (var year in o.Years) YearFilter.Items.Add(new ComboBoxItem { Content = year.ToString(), Tag = year });
        YearFilter.SelectedIndex = 0;

        // 国家
        CountryFilter.Items.Clear();
        foreach (var c in o.Countries) CountryFilter.Items.Add(new ComboBoxItem { Content = c, Tag = c });

        // 语言
        LanguageFilter.Items.Clear();
        foreach (var l in o.Languages) LanguageFilter.Items.Add(new ComboBoxItem { Content = l, Tag = l });

        // 导演
        DirectorFilter.Items.Clear();
        foreach (var d in o.Directors) DirectorFilter.Items.Add(new ComboBoxItem { Content = d, Tag = d });

        // 年份范围滑块（无有效年份时保留 XAML 默认值）
        if (o.HasYearRange)
        {
            YearRangeSlider.Minimum = o.YearMin;
            YearRangeSlider.Maximum = o.YearMax;
            YearRangeSlider.LowerValue = o.YearMin;
            YearRangeSlider.UpperValue = o.YearMax;
        }

        RatingRangeSlider.Minimum = 0;
        RatingRangeSlider.Maximum = 10;
        RatingRangeSlider.LowerValue = 0;
        RatingRangeSlider.UpperValue = 10;

        // 片长范围滑块（无有效片长时保留 XAML 默认值）
        if (o.HasRuntimeRange)
        {
            RuntimeRangeSlider.Minimum = o.RuntimeMin;
            RuntimeRangeSlider.Maximum = o.RuntimeMax;
            RuntimeRangeSlider.LowerValue = o.RuntimeMin;
            RuntimeRangeSlider.UpperValue = o.RuntimeMax;
        }

        // 加载已保存筛选列表
        LoadSavedFilterList();
    }

    // 原 CleanHtmlFragment 已抽到 EasyMovie.Core.Helpers.TextCleaner（行为逐字节一致），
    // 以便纳入单元测试保护。行为由 Tests/Core.Tests/TextCleanerTests.cs 锁定。

    private void LoadSavedFilterList()
    {
        SavedFilterCombo.Items.Clear();
        SavedFilterCombo.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_LoadFilter"), Tag = "_placeholder" });
        var filters = SavedFilter.LoadAll();
        foreach (var f in filters) SavedFilterCombo.Items.Add(new ComboBoxItem { Content = f.Name, Tag = f.Name });
        SavedFilterCombo.SelectedIndex = 0;
        DeleteFilterBtn.Visibility = Visibility.Collapsed;
    }

    private async void ApplyAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        _filterState.ResetToFirstPage();
        await LoadMoviesAsync();
    }

    private async void ResetAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        YearRangeSlider.LowerValue = YearRangeSlider.Minimum;
        YearRangeSlider.UpperValue = YearRangeSlider.Maximum;
        RatingRangeSlider.LowerValue = RatingRangeSlider.Minimum;
        RatingRangeSlider.UpperValue = RatingRangeSlider.Maximum;
        RuntimeRangeSlider.LowerValue = RuntimeRangeSlider.Minimum;
        RuntimeRangeSlider.UpperValue = RuntimeRangeSlider.Maximum;
        CountryFilter.SelectedItems.Clear();
        LanguageFilter.SelectedItems.Clear();
        DirectorFilter.SelectedItems.Clear();
        _filterState.ResetToFirstPage();
        await LoadMoviesAsync();
    }

    private void SaveFilter_Click(object sender, RoutedEventArgs e)
    {
        var dlg = CreateThemedWindow(LanguageManager.GetString("Msg_SaveFilterTitle"), 350, 160);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = LanguageManager.GetString("Msg_FilterName") + "：", Margin = new Thickness(0, 0, 0, 8) });
        var nameBox = new TextBox { Style = (Style)Application.Current.FindResource("MaterialDesignFloatingHintTextBox") };
        MaterialDesignThemes.Wpf.HintAssist.SetHint(nameBox, LanguageManager.GetString("Msg_FilterName"));
        panel.Children.Add(nameBox);
        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancelBtn = new Button { Content = LanguageManager.GetString("Msg_Cancel"), Style = (Style)Application.Current.FindResource("MaterialDesignFlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        cancelBtn.Click += (s, ev) => { dlg.Close(); };
        var saveBtn = new Button { Content = LanguageManager.GetString("CatTag_Save"), Style = (Style)Application.Current.FindResource("MaterialDesignRaisedButton") };
        saveBtn.Click += (s, ev) =>
        {
            var name = nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(name)) { AppMessageBox.ShowInfo(LanguageManager.GetString("Msg_EnterName")); return; }
            // 单一来源：先刷新权威筛选值快照，再交给纯函数映射。
            // 不再内联读取控件（历史上有过 4~6 份各自漂移的副本，是真实 bug 来源）。
            CaptureFilterValues();
            var filter = SavedFilterMapper.FromFilterValues(name, _filterState.FilterValues);
            var filters = SavedFilter.LoadAll();
            filters.Add(filter);
            SavedFilter.SaveAll(filters);
            dlg.Close();
            LoadSavedFilterList();
            AppMessageBox.ShowInfo(LanguageManager.GetString("Msg_FilterSaved"));
        };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(saveBtn);
        panel.Children.Add(btnPanel);
        dlg.Content = panel;
        dlg.ShowDialog();
    }

    // 原嵌套类 SavedFilter 已抽到 EasyMovie.Core.Models.SavedFilter（行为一致），
    // 以便纳入单元测试保护。因本文件已有 using EasyMovie.Core.Models，
    // 下方调用点无需任何改动即可解析到新类型。
    // 持久化行为由 Tests/Core.Tests/SavedFilterTests.cs 锁定（测试用临时目录，不碰用户数据）。

    private void SavedFilterCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SavedFilterCombo.SelectedItem is not ComboBoxItem ci || ci.Tag is not string name || name == "_placeholder") return;
        var filter = SavedFilter.LoadAll().FirstOrDefault(f => f.Name == name);
        if (filter == null) return;
        // 老版本保存的数据可能含 "_all" 哨兵 / 空列表 / 未归一化关键词，载入时统一清洗
        SavedFilterMapper.NormalizeLegacy(filter);

        // 应用筛选条件
        SearchBox.Text = filter.Keyword ?? "";
        if (filter.CategoryId.HasValue)
        {
            foreach (var item in CategoryFilter.Items)
                if (item is ComboBoxItem cci && cci.Tag is int cid && cid == filter.CategoryId.Value)
                    { CategoryFilter.SelectedItem = cci; break; }
        }
        else CategoryFilter.SelectedIndex = 0;

        if (filter.Status != null)
        {
            foreach (var item in StatusFilter.Items)
                if (item is ComboBoxItem si && si.Tag is string st && st == filter.Status)
                    { StatusFilter.SelectedItem = si; break; }
        }
        else StatusFilter.SelectedIndex = 0;

        YearRangeSlider.LowerValue = filter.YearFrom ?? YearRangeSlider.Minimum;
        YearRangeSlider.UpperValue = filter.YearTo ?? YearRangeSlider.Maximum;
        RatingRangeSlider.LowerValue = filter.RatingMin ?? RatingRangeSlider.Minimum;
        RatingRangeSlider.UpperValue = filter.RatingMax ?? RatingRangeSlider.Maximum;
        RuntimeRangeSlider.LowerValue = filter.RuntimeMin ?? RuntimeRangeSlider.Minimum;
        RuntimeRangeSlider.UpperValue = filter.RuntimeMax ?? RuntimeRangeSlider.Maximum;

        // 多选
        ApplyMultiSelect(CountryFilter, filter.Countries);
        ApplyMultiSelect(LanguageFilter, filter.Languages);
        ApplyMultiSelect(DirectorFilter, filter.Directors);

        DeleteFilterBtn.Visibility = Visibility.Visible;
        _filterState.ResetToFirstPage();
        _ = LoadMoviesAsync();
    }

    private static void ApplyMultiSelect(System.Windows.Controls.ListBox listBox, List<string>? values)
    {
        listBox.SelectedItems.Clear();
        if (values == null || values.Count == 0) return;
        foreach (var item in listBox.Items)
        {
            if (item is ComboBoxItem ci && ci.Tag is string tag && values.Contains(tag))
                listBox.SelectedItems.Add(ci);
        }
    }

    private void DeleteFilter_Click(object sender, RoutedEventArgs e)
    {
        if (SavedFilterCombo.SelectedItem is not ComboBoxItem ci || ci.Tag is not string name || name == "_placeholder") return;
        if (!AppMessageBox.Confirm(string.Format(LanguageManager.GetString("Msg_ConfirmDeleteFilter"), name),
            LanguageManager.GetString("Msg_Confirm"))) return;
        var filters = SavedFilter.LoadAll();
        filters.RemoveAll(f => f.Name == name);
        SavedFilter.SaveAll(filters);
        LoadSavedFilterList();
    }

    private void RangeSlider_RangeChanged(object sender, RoutedEventArgs e)
    {
        // 范围滑块值变化时的回调（可用于实时筛选）
    }

    private async Task LoadRecommendationsAsync()
    {
        try
        {
            var recommendations = await _recommendationService.GetRecommendationsAsync(20);
            if (recommendations.Count == 0)
            {
                AppMessageBox.ShowInfo(LanguageManager.GetString("Msg_NoRecommendData"), LanguageManager.GetString("Msg_Hint"));
                return;
            }

            var ownerWindow = Window.GetWindow(this) ?? Application.Current.MainWindow;
            var dlg = new Window
            {
                Title = LanguageManager.GetString("Msg_RecommendTitle"),
                Width = 1200,
                Height = 580,
                WindowStartupLocation = ownerWindow != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = ownerWindow,
                ResizeMode = ResizeMode.CanResizeWithGrip,
                Background = (Brush)Application.Current.FindResource("MaterialDesignPaper")
            };

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 标题栏
            var header = new DockPanel { Margin = new Thickness(16, 12, 16, 0) };
            var titlePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titlePanel.Children.Add(new PackIcon { Kind = PackIconKind.StarShooting, Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0), Foreground = new SolidColorBrush(Color.FromRgb(121, 134, 203)) });
            titlePanel.Children.Add(new TextBlock { Text = LanguageManager.GetString("Msg_RecommendTitle"), FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(titlePanel);
            var hint = new TextBlock { Text = "  " + LanguageManager.GetString("Msg_RecommendHint"), FontSize = 12, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hint, Dock.Right);
            header.Children.Add(hint);
            root.Children.Add(header);
            Grid.SetRow(header, 0);

            // 海报墙区域
            var wallPanel = new Grid { Margin = new Thickness(4, 4, 4, 8) };
            wallPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            wallPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            wallPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 左箭头 - 垂直居中，圆形按钮
            var leftBtn = new Button
            {
                Style = (Style)Application.Current.FindResource("MaterialDesignIconButton"),
                Content = new PackIcon { Kind = PackIconKind.ChevronLeft, Width = 36, Height = 36 },
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Width = 48, Height = 48
            };
            Grid.SetColumn(leftBtn, 0);
            wallPanel.Children.Add(leftBtn);

            // 海报墙 ScrollViewer
            var posterScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                CanContentScroll = false,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            var posterWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var rec in recommendations)
            {
                posterWrap.Children.Add(BuildPosterCard(rec));
            }
            posterScroll.Content = posterWrap;
            Grid.SetColumn(posterScroll, 1);
            wallPanel.Children.Add(posterScroll);

            // 右箭头 - 垂直居中，圆形按钮
            var rightBtn = new Button
            {
                Style = (Style)Application.Current.FindResource("MaterialDesignIconButton"),
                Content = new PackIcon { Kind = PackIconKind.ChevronRight, Width = 36, Height = 36 },
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Width = 48, Height = 48
            };
            Grid.SetColumn(rightBtn, 2);
            wallPanel.Children.Add(rightBtn);

            // 左右按钮滚动
            leftBtn.Click += (s, e) => posterScroll.ScrollToHorizontalOffset(posterScroll.HorizontalOffset - 360);
            rightBtn.Click += (s, e) => posterScroll.ScrollToHorizontalOffset(posterScroll.HorizontalOffset + 360);
            // 鼠标滚轮横向滚动
            posterScroll.PreviewMouseWheel += (s, e) =>
            {
                posterScroll.ScrollToHorizontalOffset(posterScroll.HorizontalOffset - e.Delta);
                e.Handled = true;
            };

            root.Children.Add(wallPanel);
            Grid.SetRow(wallPanel, 1);
            dlg.Content = root;
            dlg.ShowDialog();
        }
        catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
    }

    private Border BuildPosterCard(RecommendedMovie rec)
    {
        var movie = rec.Movie;
        var dividerBrush = SafeFindBrush("MaterialDesignDivider", Color.FromRgb(48, 48, 48));
        var hintBrush = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117));
        var bodyBrush = SafeFindBrush("MaterialDesignBody", Colors.White);

        var card = new Border
        {
            Width = 200,
            Margin = new Thickness(6, 6, 6, 6),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Background = (Brush)Application.Current.FindResource("MaterialDesignCardBackground"),
            Tag = movie
        };

        var stack = new StackPanel();

        // 海报区域（带播放按钮叠加）
        var posterGrid = new Grid { Height = 260 };

        var posterBorder = new Border { ClipToBounds = true, CornerRadius = new CornerRadius(8, 8, 0, 0) };
        var img = new Image { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        if (movie.PosterData != null && movie.PosterData.Length > 0)
        {
            try
            {
                var bitmap = new BitmapImage();
                using var ms = new MemoryStream(movie.PosterData);
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = ms; bitmap.EndInit(); bitmap.Freeze();
                img.Source = bitmap;
            }
            catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
        }

        if (img.Source != null)
        {
            posterBorder.Child = img;
        }
        else
        {
            var ph = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Background = dividerBrush };
            ph.Children.Add(new PackIcon { Kind = PackIconKind.MovieOpen, Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center, Foreground = hintBrush });
            posterBorder.Child = ph;
        }

        posterGrid.Children.Add(posterBorder);

        // 播放按钮叠加层
        if (!string.IsNullOrEmpty(movie.FilePath))
        {
            var playBg = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0));
            var playBgHover = new SolidColorBrush(Color.FromArgb(220, 121, 134, 203));
            var playOverlay = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Width = 44, Height = 44,
                CornerRadius = new CornerRadius(22),
                Background = playBg,
                Cursor = System.Windows.Input.Cursors.Hand,
                RenderTransform = new ScaleTransform(1, 1),
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var playIcon = new PackIcon { Kind = PackIconKind.Play, Width = 22, Height = 22, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var playContainer = new Grid();
            playContainer.Children.Add(playIcon);
            playOverlay.Child = playContainer;
            playOverlay.MouseEnter += (s, e) => { playOverlay.Background = playBgHover; playOverlay.RenderTransform = new ScaleTransform(1.15, 1.15); };
            playOverlay.MouseLeave += (s, e) => { playOverlay.Background = playBg; playOverlay.RenderTransform = new ScaleTransform(1, 1); };
            playOverlay.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                VideoPlayerHelper.Play(movie);
            };
            posterGrid.Children.Add(playOverlay);
        }

        // 底部渐变标题条
        var infoBar = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(8, 6, 8, 6)
        };
        var gradBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        gradBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        gradBrush.GradientStops.Add(new GradientStop(Color.FromArgb(180, 0, 0, 0), 0.5));
        gradBrush.GradientStops.Add(new GradientStop(Color.FromArgb(230, 0, 0, 0), 1));
        infoBar.Background = gradBrush;

        var infoStack = new StackPanel();
        infoStack.Children.Add(new TextBlock { Text = movie.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        if (movie.Year > 0) metaRow.Children.Add(new TextBlock { Text = movie.Year.ToString(), FontSize = 10, Foreground = ColorToBrush(Color.FromArgb(187, 255, 255, 255)), Margin = new Thickness(0, 0, 8, 0) });
        if (movie.Rating.HasValue) metaRow.Children.Add(new TextBlock { Text = "⭐" + movie.Rating, FontSize = 10, Foreground = Brushes.Gold });
        infoStack.Children.Add(metaRow);
        infoBar.Child = infoStack;
        posterGrid.Children.Add(infoBar);

        stack.Children.Add(posterGrid);

        // 详细信息区域（和主界面左侧详情一致）
        var detailPanel = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };

        if (!string.IsNullOrEmpty(movie.OriginalTitle))
            detailPanel.Children.Add(new TextBlock { Text = movie.OriginalTitle, FontSize = 10, Foreground = hintBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });

        // 年份/时长/评分
        var metaLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var yearFormat = LanguageManager.GetString("Msg_YearFormat");
        var minSuffix = LanguageManager.GetString("Msg_MinuteSuffix");
        if (movie.Year > 0) metaLine.Children.Add(new TextBlock { Text = string.Format(yearFormat, movie.Year), FontSize = 11, Foreground = bodyBrush, Margin = new Thickness(0, 0, 8, 0) });
        if (movie.Runtime.HasValue) metaLine.Children.Add(new TextBlock { Text = movie.Runtime + minSuffix, FontSize = 11, Foreground = bodyBrush, Margin = new Thickness(0, 0, 8, 0) });
        if (movie.Rating.HasValue) metaLine.Children.Add(new TextBlock { Text = "⭐" + movie.Rating, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(255, 215, 0)) });
        if (metaLine.Children.Count > 0) detailPanel.Children.Add(metaLine);

        if (!string.IsNullOrEmpty(movie.Director))
            detailPanel.Children.Add(new TextBlock { Text = "🎬 " + movie.Director, FontSize = 11, Foreground = bodyBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
        if (!string.IsNullOrEmpty(movie.Country))
            detailPanel.Children.Add(new TextBlock { Text = "🌍 " + movie.Country, FontSize = 11, Foreground = bodyBrush, Margin = new Thickness(0, 0, 0, 2) });
        if (!string.IsNullOrEmpty(movie.Cast))
            detailPanel.Children.Add(new TextBlock { Text = "🎭 " + movie.Cast, FontSize = 11, Foreground = bodyBrush, TextWrapping = TextWrapping.Wrap, MaxHeight = 36, Margin = new Thickness(0, 0, 0, 2) });

        // 观看状态
        var statusText = movie.WatchStatus switch
        {
            WatchStatus.WantToWatch => LanguageManager.GetString("WatchStatus_WantToWatch"),
            WatchStatus.Watched => LanguageManager.GetString("WatchStatus_Watched"),
            _ => ""
        };
        if (!string.IsNullOrEmpty(statusText))
            detailPanel.Children.Add(new TextBlock { Text = statusText, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(255, 215, 0)), Margin = new Thickness(0, 0, 0, 2) });

        // 简介。显示侧兜底剥 HTML（与 MainWindow 详情面板同一原则：UI 不假设数据干净），
        // 否则推荐卡上会露出 <p> 这类原始标签。
        if (!string.IsNullOrEmpty(movie.Synopsis))
            detailPanel.Children.Add(new TextBlock { Text = TextCleaner.StripHtml(movie.Synopsis), FontSize = 10, Foreground = hintBrush, TextWrapping = TextWrapping.Wrap, MaxHeight = 48, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });

        // 推荐理由
        if (!string.IsNullOrEmpty(rec.Reason))
        {
            var reasonBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(40, 121, 134, 203)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            reasonBadge.Child = new TextBlock { Text = rec.Reason, FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(121, 134, 203)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 };
            detailPanel.Children.Add(reasonBadge);
        }

        stack.Children.Add(detailPanel);
        card.Child = stack;

        // 点击卡片显示主界面详情
        card.MouseLeftButtonUp += (s, e) =>
        {
            if (e.Handled) return;
            _mainWindow?.ShowMovieDetail(movie);
        };

        // 异步加载远程海报
        if (img.Source == null && !string.IsNullOrEmpty(movie.PosterUrl))
        {
            _ = LoadPosterAsync(img, posterBorder, movie.PosterUrl, dividerBrush);
        }

        return card;
    }

    private static readonly HttpClient _httpClient = EasyMovie.Core.HttpClientFactory.Create();

    private static async Task<byte[]?> DownloadPosterAsync(int id, string url)
    {
        // 磁盘缓存命中：直接读文件，避免重复下载
        var cached = EasyMovie.Client.Helpers.PosterCache.LoadBytes(id);
        if (cached != null) return cached;

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (url.Contains("themoviedb.org") || url.Contains("tmdb.org"))
            req.Headers.Referrer = new Uri("https://www.themoviedb.org/");
        else if (url.Contains("douban"))
            req.Headers.Referrer = new Uri("https://movie.douban.com/");
        using var resp = await _httpClient.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return null;
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        EasyMovie.Client.Helpers.PosterCache.Save(id, bytes);
        return bytes;
    }

    private async Task LoadPosterAsync(Image img, Border posterBorder, string posterUrl, Brush fallbackBg)
    {
        try
        {
            var bytes = await _httpClient.GetByteArrayAsync(posterUrl);
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(bytes); bmp.EndInit(); bmp.Freeze();
            img.Source = bmp;
            if (posterBorder.Child is not Image) posterBorder.Child = img;
        }
        catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
    }

    private static Brush SafeFindBrush(string resourceKey, Color fallback)
    {
        var brush = Application.Current.TryFindResource(resourceKey) as Brush;
        if (brush != null) return brush;
        var solid = new SolidColorBrush(fallback);
        solid.Freeze();
        return solid;
    }

    private async void RecommendToggle_Click(object sender, RoutedEventArgs e)
    {
        await LoadRecommendationsAsync();
    }

    private static SolidColorBrush ColorToBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void MovieDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateBatchPanel();
        // syncListSelection: false —— 选中动作本来就是这次点击产生的，不能再让详情加载完成后的
        // 延迟回调反向重设选中项（那正是"鼠标切换选中记录时自行乱点"的来源）。
        if (MovieDataGrid.SelectedItems.Count == 1 && MovieDataGrid.SelectedItem is Movie movie)
            _mainWindow?.ShowMovieDetail(movie, syncListSelection: false);
    }

    private void RenderCardView(List<Movie> movies)
    {
        _selectedCardIds.Clear();
        _cardMovies = movies;
        CardList.ItemsSource = movies;
    }

    /// <summary>卡片单击：复用原自定义逻辑——Ctrl 多选入批量，否则打开详情；并阻止 ListBox 自带选择。</summary>
    private void CardList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_filterState.ViewMode != ViewMode.Card) return;
        var movie = GetCardMovieFromEvent(e);
        if (movie == null) return;

        e.Handled = true; // 阻止 ListBox 自带选择，完全由 _selectedCardIds 控制批量状态
        int id = movie.Id;
        if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            if (_selectedCardIds.Contains(id)) _selectedCardIds.Remove(id);
            else _selectedCardIds.Add(id);
            UpdateBatchPanel();
        }
        else if (_selectedCardIds.Count > 0 && _selectedCardIds.Contains(id))
        {
            _selectedCardIds.Remove(id);
            UpdateBatchPanel();
        }
        else
        {
            _selectedCardIds.Clear();
            _mainWindow?.ShowMovieDetail(movie, syncListSelection: false);
            OpenDetailView(id);
        }
    }

    private static Movie? GetCardMovieFromEvent(MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not ListBoxItem)
            dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
        if (dep is ListBoxItem item && item.DataContext is Movie m) return m;
        return null;
    }

    private static Window CreateThemedWindow(string title, double width, double height)
    {
        return new Window
        {
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(Application.Current.MainWindow),
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("MaterialDesignPaper")
        };
    }

    private void OpenDetailView(int movieId)
    {
        var detailView = new MovieDetailView(movieId, _movieService, _categoryService, _tagService);
        detailView.MovieSaved += async (s, e) => { await LoadMoviesAsync(); await RefreshCategoryFilterAsync(); };
        detailView.MovieAdded += async (s, id) => await FetchMovieInfoAsync(id);
        detailView.MovieDeleted += async (s, e) => { await LoadMoviesAsync(); await RefreshCategoryFilterAsync(); };
        var w = CreateThemedWindow(movieId == 0 ? LanguageManager.GetString("Movie_AddTitle") : LanguageManager.GetString("Movie_DetailTitle"), 700, 780);
        w.Content = detailView;
        w.ResizeMode = ResizeMode.CanResize;
        w.ShowDialog();
    }

    private async Task FetchMovieInfoAsync(int movieId)
    {
        var m = await _movieService.GetByIdAsync(movieId);
        if (m == null || string.IsNullOrWhiteSpace(m.Title)) return;

        _mainWindow?.SetStatus($"🔍 {LanguageManager.GetString("Msg_FetchingInfo")}: {m.Title}", true);
        try
        {
            var tmdbKey = EasyMovie.Core.AppSettings.TmdbApiKey;
            var douban = new DoubanApiClient();
            var maoyan = new MaoyanApiClient();
            var tmdb = new TmdbApiClient(tmdbKey ?? "");

            var chineseKw = DoubanApiClient.ExtractChineseKeyword(m.Title);
            var engHint = DoubanApiClient.ExtractEnglishHint(m.Title);

            var searchKeywords = new List<string>();
            if (!string.IsNullOrWhiteSpace(chineseKw)) searchKeywords.Add(chineseKw);
            if (!string.IsNullOrWhiteSpace(engHint) && engHint != chineseKw) searchKeywords.Add(engHint);
            if (!searchKeywords.Contains(m.Title)) searchKeywords.Add(m.Title);

            MovieSearchResult? info = null;

            foreach (var kw in searchKeywords)
            {
                if (info != null) break;

                var sr = await douban.SearchAsync(new MovieSearchRequest { Keyword = kw, Page = 1, PageSize = 5 });
                if (sr.Results.Count > 0)
                {
                    MovieSearchResult? best = null;
                    if (!string.IsNullOrEmpty(engHint))
                        foreach (var r in sr.Results)
                            if (!string.IsNullOrEmpty(r.OriginalTitle) && r.OriginalTitle.Contains(engHint, StringComparison.OrdinalIgnoreCase)) { best = r; break; }
                    if (best == null && m.Year > 0)
                        best = sr.Results.FirstOrDefault(r => r.Year == m.Year);
                    if (best == null) best = sr.Results[0];
                    info = await douban.GetDetailAsync(best.ExternalId ?? "") ?? best;
                }
            }

            if (info == null)
            {
                foreach (var kw in searchKeywords)
                {
                    if (info != null) break;
                    var sr2 = await maoyan.SearchAsync(new MovieSearchRequest { Keyword = kw, Page = 1, PageSize = 3 });
                    if (sr2.Results.Count > 0)
                    {
                        var detail = await maoyan.GetDetailAsync(sr2.Results[0].ExternalId ?? "");
                        info = detail ?? sr2.Results[0];
                    }
                }
            }

            if (info == null)
            {
                var tmdbKw = !string.IsNullOrWhiteSpace(engHint) ? engHint : searchKeywords.FirstOrDefault() ?? m.Title;
                var sr3 = await tmdb.SearchAsync(new MovieSearchRequest { Keyword = tmdbKw, Page = 1, PageSize = 5 });
                if (sr3.Results.Count > 0)
                {
                    MovieSearchResult? best = null;
                    if (m.Year > 0)
                        best = sr3.Results.FirstOrDefault(r => r.Year == m.Year);
                    if (best == null) best = sr3.Results[0];
                    info = await tmdb.GetDetailAsync(best.ExternalId ?? "") ?? best;
                }
            }

            if (info != null)
            {
                bool dirInvalid = string.IsNullOrEmpty(m.Director) ||
                    Regex.IsMatch(m.Director ?? "", @"^\d{4}-\d{2}-\d{2}$") ||
                    Regex.IsMatch(m.Director ?? "", @"^\d{4}$");
                var fetchCleanedDir = MovieCreditCleaner.CleanDirector(TextCleaner.StripHtml(info.Director ?? ""));
                if (!string.IsNullOrEmpty(fetchCleanedDir) && fetchCleanedDir != m.Director) m.Director = fetchCleanedDir;
                else if (dirInvalid && string.IsNullOrEmpty(fetchCleanedDir)) m.Director = "";
                // 先清洗再比较（导演字段已是这个写法）：拿原始值比较、写入清洗值会让两者永远不等，
                // 每次刷新都把同一批电影重复判定为已更新并回写。
                var fetchedCast = TextCleaner.StripHtml(info.Cast);
                if (!string.IsNullOrEmpty(fetchedCast) && fetchedCast != m.Cast) m.Cast = fetchedCast;
                var fetchedCountry = TextCleaner.StripHtml(info.Country);
                if (!string.IsNullOrEmpty(fetchedCountry) && fetchedCountry != m.Country) m.Country = fetchedCountry;
                var fetchedSynopsis = TextCleaner.StripHtml(info.Synopsis);
                if (!string.IsNullOrEmpty(fetchedSynopsis) && fetchedSynopsis != m.Synopsis) m.Synopsis = fetchedSynopsis;
                if (!string.IsNullOrEmpty(info.PosterUrl) && info.PosterUrl != m.PosterUrl)
                {
                    m.PosterUrl = info.PosterUrl;
                    try
                    {
                        var posterBytes = await DownloadPosterAsync(m.Id, info.PosterUrl);
                        if (posterBytes != null) m.PosterData = posterBytes;
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }
                if (info.Runtime.HasValue && !m.Runtime.HasValue) m.Runtime = info.Runtime;
                if (info.Year > 0 && m.Year == 0) m.Year = info.Year;
                if (!string.IsNullOrEmpty(info.OriginalTitle) && string.IsNullOrEmpty(m.OriginalTitle)) m.OriginalTitle = info.OriginalTitle;
                if (info.Source == "douban") m.DoubanId = info.ExternalId;
                else if (info.Source == "tmdb") m.TmdbId = info.ExternalId;

                if (!string.IsNullOrEmpty(info.Country) && !m.CategoryId.HasValue)
                {
                    var firstCountry = CountryNameHelper.FirstValid(info.Country);
                    if (!string.IsNullOrEmpty(firstCountry) && CategoryNameValidator.IsValidCategoryName(firstCountry))
                    {
                        try { var category = await _categoryService.GetOrCreateByNameAsync(firstCountry); m.CategoryId = category.Id; } catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                    }
                }

                await _movieService.UpdateAsync(m);
                _mainWindow?.ShowMovieDetail(m);
            }
        }
        catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
        finally
        {
            await LoadMoviesAsync();
            await RefreshCategoryFilterAsync();
            _mainWindow?.SetStatus($"✅ {m.Title}");
        }
    }

    // 搜索框防抖：输入过程中不立即查库，停止输入 350ms 后才触发一次查询，避免逐字符全量刷新卡顿
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }
    private void SearchDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        if (_isSearching) { _searchDebounceTimer.Start(); return; } // 上一次查询未结束，稍后重试
        _ = SearchDebouncedAsync();
    }
    private async Task SearchDebouncedAsync()
    {
        _isSearching = true;
        try { _filterState.ResetToFirstPage(); await LoadMoviesAsync(); }
        finally { _isSearching = false; }
    }
    private async void Filter_Changed(object sender, SelectionChangedEventArgs e) { if (_isPopulatingFilter) return; _filterState.ResetToFirstPage(); await LoadMoviesAsync(); }

    private async void QuickFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (_movieService == null) return;
        _quickFilterFavorites = QuickFilterFavorites.IsChecked == true;
        _quickFilterWatchlist = QuickFilterWatchlist.IsChecked == true;
        _filterState.ResetToFirstPage();
        await LoadMoviesAsync();
    }
    private async void TableViewBtn_Click(object sender, RoutedEventArgs e) { _filterState.SetTable(); UpdateViewButtons(); await LoadMoviesAsync(); }
    private async void CardViewBtn_Click(object sender, RoutedEventArgs e) { _filterState.SetCard(); UpdateViewButtons(); await LoadMoviesAsync(); }
    private async void PosterViewBtn_Click(object sender, RoutedEventArgs e) { _filterState.SetPoster(); UpdateViewButtons(); await LoadMoviesAsync(); }
    private async void CollectionView_Click(object sender, RoutedEventArgs e) { _filterState.SetCollection(); UpdateViewButtons(); await LoadCollectionViewAsync(); }

    private void UpdateViewButtons()
    {
        var selectedBg = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        TableViewBtn.Background = (_filterState.ViewMode == ViewMode.Table) ? selectedBg : Brushes.Transparent;
        CardViewBtn.Background = (_filterState.ViewMode == ViewMode.Card) ? selectedBg : Brushes.Transparent;
        PosterViewBtn.Background = (_filterState.ViewMode == ViewMode.Poster) ? selectedBg : Brushes.Transparent;
    }
    private void AddMovie_Click(object sender, RoutedEventArgs e) => OpenDetailView(0);

    private void OnlineSearch_Click(object sender, RoutedEventArgs e)
    {
        var sv = new OnlineSearchView(EasyMovie.Core.AppSettings.TmdbApiKey);
        sv.MovieAdded += async (s, ev) => { await LoadMoviesAsync(); await RefreshCategoryFilterAsync(); };
        var w = CreateThemedWindow(LanguageManager.GetString("MovieLib_OnlineSearch"), 800, 650);
        w.Content = sv;
        w.ShowDialog();
    }

    private void MovieDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (MovieDataGrid.SelectedItem is Movie m) OpenDetailView(m.Id); }

    private void MovieDataGrid_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null)
        {
            if (dep is DataGridRow row)
            {
                // 按住 Ctrl / Shift 时**一律放行给 DataGrid 原生多选逻辑**：
                // 原先这里是 `row.IsSelected = !row.IsSelected`，而 DataGrid 自己在 Ctrl+点击时
                // 也会 toggle 一次 —— 两次翻转互相抵消，Ctrl 多选实际完全失效
                // （用户表现为"按住 Ctrl 点没反应/点不中"，只能反复乱点）。
                // Shift 的范围选择同理必须交给原生逻辑，这里手动改 SelectedItem 会把它破坏掉。
                var mods = System.Windows.Input.Keyboard.Modifiers;
                if (!mods.HasFlag(System.Windows.Input.ModifierKeys.Control) &&
                    !mods.HasFlag(System.Windows.Input.ModifierKeys.Shift))
                {
                    grid.SelectedItem = row.Item;
                }
                return;
            }
            if (dep is Visual v) dep = VisualTreeHelper.GetParent(v);
            else break;
        }
    }
    private void PosterWall_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (PosterWall.SelectedItem is Movie m) OpenDetailView(m.Id); }
    private void PosterWall_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateBatchPanel();
        // 同 MovieDataGrid_SelectionChanged：点击产生的选中，不回写。
        if (PosterWall.SelectedItems.Count == 1 && PosterWall.SelectedItem is Movie movie)
            _mainWindow?.ShowMovieDetail(movie, syncListSelection: false);
    }
    private void EditMovie_Click(object sender, RoutedEventArgs e) { if (sender is Button b && b.Tag is int id) OpenDetailView(id); }
    private async void DeleteMovie_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is int id && AppMessageBox.Confirm(LanguageManager.GetString("Movie_ConfirmDelete"), LanguageManager.GetString("Msg_Confirm")))
        {
            // 只需要 FilePath：走单列窄查询，别为拿一个路径把整行（含 86KB 海报）读进来。
            var filePath = await _movieService.GetFilePathAsync(id);
            if (filePath != null)
                AppSettings.MarkFileDeleted(filePath);
            await _movieService.DeleteAsync(id);
            EasyMovie.Client.Helpers.PosterCache.Delete(id);
            await LoadMoviesAsync();
            await RefreshCategoryFilterAsync();
        }
    }

    private async void FavoriteToggle_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBlock tb && tb.Tag is int id)
        {
            var movie = await _movieService.GetByIdAsync(id);
            if (movie != null)
            {
                movie.IsFavorite = !movie.IsFavorite;
                await _movieService.UpdateAsync(movie);
                tb.Text = movie.IsFavorite ? "★" : "☆";
                _mainWindow?.ShowMovieDetail(movie);
            }
        }
    }

    private async void WatchStatusToggle_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBlock tb && tb.Tag is int id)
        {
            var movie = await _movieService.GetByIdAsync(id);
            if (movie != null)
            {
                var nextStatus = movie.WatchStatus switch
                {
                    WatchStatus.NotWatched => WatchStatus.WantToWatch,
                    WatchStatus.WantToWatch => WatchStatus.Watched,
                    WatchStatus.Watched => WatchStatus.NotWatched,
                    _ => WatchStatus.NotWatched
                };

                if (nextStatus == WatchStatus.Watched)
                {
                    // 手动标记已看：与播放完成共用同一落库口径（已看 + 当日仅一条 WatchLog），
                    // 只写目标列，不再整实体 Update（避免把海报 BLOB 回写一遍）。
                    await new WatchCompletionService(_context).CompleteAsync(id, DateTime.Today);
                    movie.WatchStatus = WatchStatus.Watched;
                    movie.WatchDate = DateTime.Today;
                }
                else
                {
                    if (!await _movieService.SetWatchStatusAsync(id, nextStatus, null)) return;
                    movie.WatchStatus = nextStatus;
                    movie.WatchDate = null;
                }

                tb.Text = movie.WatchStatus switch
                {
                    WatchStatus.NotWatched => LanguageManager.GetString("MovieLib_NotWatched"),
                    WatchStatus.WantToWatch => "🕐 " + LanguageManager.GetString("MovieLib_WantToWatch"),
                    WatchStatus.Watched => "✅ " + LanguageManager.GetString("MovieLib_Watched"),
                    _ => ""
                };
                tb.Foreground = movie.WatchStatus switch
                {
                    WatchStatus.NotWatched => new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)),
                    WatchStatus.WantToWatch => new SolidColorBrush(Color.FromRgb(0x26, 0xA6, 0x9A)),
                    WatchStatus.Watched => new SolidColorBrush(Color.FromRgb(0x66, 0xBB, 0x6A)),
                    _ => Brushes.Gray
                };
                _mainWindow?.ShowMovieDetail(movie);
            }
        }
    }

    private async void PlayMovie_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not int id) return;
        var m = await _movieService.GetByIdAsync(id);
        if (m == null) return;
        if (string.IsNullOrEmpty(m.FilePath)) { AppMessageBox.ShowInfo(LanguageManager.GetString("Msg_NoFilePath"), LanguageManager.GetString("Msg_Hint")); return; }
        if (!File.Exists(m.FilePath)) { AppMessageBox.ShowWarning(string.Format(LanguageManager.GetString("Msg_FileNotFound"), m.FilePath), LanguageManager.GetString("Msg_Hint")); return; }

        // 播放 ≠ 看完：这里只做存在性检查并启动播放器，不再写 WatchStatus / WatchLog。
        // 已看状态与观影记录改由播放器在「播放到 90% 或 EndReached」时经
        // WatchCompletionService 幂等落库；打开两秒就退出不会污染观看数据。
        _mainWindow?.ShowMovieDetail(m);
        VideoPlayerHelper.Play(m);
    }

    private async void FetchInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is int id)
        {
            b.IsEnabled = false;
            _mainWindow?.SetStatus(LanguageManager.GetString("Movie_FetchingInfo"), true);
            // 超时提示定时器：3秒后开始显示已用秒数，每秒更新
            var fetchStartTime = DateTime.UtcNow;
            var slowTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            string? currentStatus = null;
            slowTimer.Tick += (s, e) =>
            {
                var elapsed = (int)(DateTime.UtcNow - fetchStartTime).TotalSeconds;
                if (elapsed >= 3 && !string.IsNullOrEmpty(currentStatus))
                    _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Movie_FetchSearchingSeconds"), currentStatus, elapsed), true);
            };
            void SetStatusWithTimer(string msg, bool busy = true)
            {
                currentStatus = msg;
                _mainWindow?.SetStatus(msg, busy);
                slowTimer.Stop(); slowTimer.Start();
            }
            try
            {
                // 总体超时：60 秒（4个数据源级联）
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var ct = cts.Token;

                var m = await _movieService.GetByIdAsync(id);
                if (m == null || string.IsNullOrWhiteSpace(m.Title)) { _mainWindow?.SetStatus(LanguageManager.GetString("Lib_MovieNotFound")); return; }

                // 记录获取前是否缺少关键信息，用于区分"首次获取"与"重新获取"
                bool wasIncomplete = string.IsNullOrEmpty(m.Director) || !m.CategoryId.HasValue
                    || string.IsNullOrEmpty(m.Country) || string.IsNullOrEmpty(m.PosterUrl);

                // 使用统一调度器：豆瓣 → TMDB → OMDb → 百度百科 → 手动搜索
                var fetcher = new EasyMovie.Tools.MovieApi.MovieInfoFetcher
                {
                    Progress = new Progress<string>(msg => SetStatusWithTimer(msg)),
                    ManualSearchCallback = async (defaultTitle) =>
                    {
                        // 全部数据源失败时，弹窗让用户输入搜索关键词
                        string? userInput = null;
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            var dlg = CreateThemedWindow(LanguageManager.GetString("Lib_ManualSearchTitle"), 450, 200);
                            var tb = new TextBlock { Text = LanguageManager.GetString("Lib_ManualSearchPrompt"), Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap };
                            var input = new TextBox { Text = defaultTitle, Margin = new Thickness(10, 0, 10, 10), FontSize = 14 };
                            input.SelectAll();
                            input.Focus();
                            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
                            var okBtn = new Button { Content = LanguageManager.GetString("Msg_Search"), Width = 80, Height = 30, Margin = new Thickness(4, 0, 0, 0) };
                            var cancelBtn = new Button { Content = LanguageManager.GetString("Msg_Cancel"), Width = 80, Height = 30, Margin = new Thickness(4, 0, 0, 0) };
                            okBtn.Click += (s, e) => { userInput = input.Text.Trim(); dlg.DialogResult = true; dlg.Close(); };
                            cancelBtn.Click += (s, e) => { dlg.DialogResult = false; dlg.Close(); };
                            btnPanel.Children.Add(okBtn);
                            btnPanel.Children.Add(cancelBtn);
                            var panel = new StackPanel();
                            panel.Children.Add(tb);
                            panel.Children.Add(input);
                            panel.Children.Add(btnPanel);
                            dlg.Content = panel;
                            dlg.ShowDialog();
                        });
                        return await Task.FromResult(userInput);
                    }
                };

                var fetchResult = await fetcher.FetchAsync(m, ct);
                var info = fetchResult.Info;
                var source = fetchResult.Source;

                if (info == null) { _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_NotFoundStatus"), m.Title), false); await Task.Delay(4000); return; }

                var updated = false;
                // 判断当前导演是否无效（日期、职业标签、空值等）—— 用 CleanDirector 清理后为空即无效
                var currentCleanedDir = MovieCreditCleaner.CleanDirector(TextCleaner.StripHtml(m.Director ?? ""));
                bool currentDirInvalid = string.IsNullOrEmpty(currentCleanedDir);
                // 先清理新导演数据，再比较
                var cleanedDir = MovieCreditCleaner.CleanDirector(TextCleaner.StripHtml(info.Director ?? ""));
                if (!string.IsNullOrEmpty(cleanedDir) && cleanedDir != currentCleanedDir) { m.Director = cleanedDir; updated = true; }
                // 当前导演无效但新数据也没有有效导演时，清空无效值
                else if (currentDirInvalid && string.IsNullOrEmpty(cleanedDir) && !string.IsNullOrEmpty(m.Director)) { m.Director = ""; updated = true; }
                // 先清洗再比较（与导演字段同一套写法）：若拿原始值比较、写入清洗值，
                // 两者永远不等 → 每次手动刷新都会把同一批电影重复判定为已更新并回写。
                var cleanCast = TextCleaner.StripHtml(info.Cast);
                if (!string.IsNullOrEmpty(cleanCast) && cleanCast != m.Cast) { m.Cast = cleanCast; updated = true; }
                var cleanCountry = TextCleaner.StripHtml(info.Country);
                if (!string.IsNullOrEmpty(cleanCountry) && cleanCountry != m.Country) { m.Country = cleanCountry; updated = true; }
                if (!string.IsNullOrEmpty(info.Language) && info.Language != m.Language) { m.Language = info.Language; updated = true; }
                var cleanSynopsis = TextCleaner.StripHtml(info.Synopsis);
                if (!string.IsNullOrEmpty(cleanSynopsis) && cleanSynopsis != m.Synopsis) { m.Synopsis = cleanSynopsis; updated = true; }
                if (!string.IsNullOrEmpty(info.PosterUrl) && info.PosterUrl != m.PosterUrl)
                {
                    m.PosterUrl = info.PosterUrl;
                    updated = true;
                    // 下载海报存入数据库
                    try
                    {
                        var posterBytes = await DownloadPosterAsync(m.Id, info.PosterUrl);
                        if (posterBytes != null) m.PosterData = posterBytes;
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }
                if (info.Runtime.HasValue && info.Runtime != m.Runtime) { m.Runtime = info.Runtime; updated = true; }
                if (info.Year > 0 && info.Year != m.Year) { m.Year = info.Year; updated = true; }
                if (source.Contains("douban") && !string.IsNullOrEmpty(info.ExternalId) && info.ExternalId != m.DoubanId) { m.DoubanId = info.ExternalId; updated = true; }
                if (source.Contains("tmdb") && !string.IsNullOrEmpty(info.ExternalId) && info.ExternalId != m.TmdbId) { m.TmdbId = info.ExternalId; updated = true; }

                if (!string.IsNullOrEmpty(info.Country))
                {
                    // 按分隔符拆分国家，但不按空格拆分（英文国名如"United States of America"含空格）
                    var firstCountry = CountryNameHelper.FirstValid(info.Country);
                    if (!string.IsNullOrEmpty(firstCountry) && CategoryNameValidator.IsValidCategoryName(firstCountry))
                    {
                        try
                        {
                            var category = await _categoryService.GetOrCreateByNameAsync(firstCountry);
                            if (m.CategoryId != category.Id)
                            {
                                m.CategoryId = category.Id;
                                updated = true;
                            }
                        }
                        catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                    }
                }

                // 类型 → 标签：OMDb/TMDB/豆瓣返回的类型在这里落成 MovieTags。
                // 这是「存量影片打标」的入口；只做增量合并，绝不覆盖用户手工标签。
                var tagsChanged = false;
                if (info.Genres is { Count: > 0 })
                {
                    try
                    {
                        var newTagIds = new List<int>();
                        foreach (var genreName in info.Genres
                                     .Where(g => !string.IsNullOrWhiteSpace(g))
                                     .Distinct(StringComparer.Ordinal))
                        {
                            try { newTagIds.Add((await _tagService.GetOrCreateByNameAsync(genreName)).Id); }
                            catch (ArgumentException) { /* 非法类型名跳过，不让整部影片的刷新失败 */ }
                        }

                        if (newTagIds.Count > 0)
                        {
                            var existingTags = await _tagService.GetTagsForMovieAsync(m.Id);
                            var existingIds = existingTags.Select(t => t.Id).ToHashSet();
                            var mergedIds = existingIds.Concat(newTagIds).Distinct().ToList();
                            if (mergedIds.Count > existingIds.Count)
                            {
                                await _movieService.SetTagsAsync(m.Id, mergedIds);
                                tagsChanged = true;
                            }
                        }
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }

                if (updated) { await _movieService.UpdateAsync(m);
                    // UpdateAsync 会把含 PosterData 的实体挂到 View 长期存活的 _context 上；
                    // 单部抓取完成后立即清空跟踪，避免海报常驻内存（与批量路径一致）。
                    _context.ChangeTracker.Clear();
                    _mainWindow?.ShowMovieDetail(m); await LoadMoviesAsync(); await RefreshCategoryFilterAsync(); _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_UpdatedStatus"), source, m.Title)); }
                else if (!wasIncomplete) _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_NoUpdateNeeded"), m.Title));

                // 仅类型标签有新增（其它字段无变化）时也要刷新详情面板，让标签立即可见。
                if (tagsChanged && !updated) _mainWindow?.ShowMovieDetail(m);
            }
            catch (OperationCanceledException) { _mainWindow?.SetStatus(LanguageManager.GetString("Lib_SearchTimeout"), false); await Task.Delay(3000); }
            catch (Exception ex) { _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_FetchFailedStatus"), ex.Message)); }
            finally
            {
                slowTimer.Stop();
                b.IsEnabled = true;
                await Task.Delay(2000);
                _mainWindow?.ClearStatus();
            }
        }
    }

    private async void FetchAll_Click(object sender, RoutedEventArgs e)
    {
        _isFetchingAll = true;
        var fetchBtn = sender as Button;
        try
        {
        var cookie = EasyMovie.Core.AppSettings.DoubanCookie;
        var tmdbKey = EasyMovie.Core.AppSettings.TmdbApiKey;

        var (keyword, categoryId, status) = GetFilterValues();
        var sortInfo = GetSortInfo();
        var year = GetYearFilter();
        var (all, _) = await _movieService.SearchAsync(keyword, categoryId, null, year, year, null, null, status, null, null, null, null, null, sortInfo.sortBy, sortInfo.sortDesc, 1, 1000, includePosterData: false);
        var needFetch = all.Where(m => string.IsNullOrEmpty(m.Director) || !m.CategoryId.HasValue || string.IsNullOrEmpty(m.Country) || string.IsNullOrEmpty(m.PosterUrl)).ToList();
        if (needFetch.Count == 0) { AppMessageBox.ShowInfo(LanguageManager.GetString("Movie_AllHaveInfo")); return; }

        _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Movie_FetchAllProgress"), needFetch.Count), true);
        if (fetchBtn != null) fetchBtn.IsEnabled = false;

        var done = 0;
        var failed = 0;
        var quotaSkipped = 0;   // 豆瓣搜索门控暂停期间被跳过的（不是「未收录」，稍后可重试）
        var updatedMovies = new List<Movie>();
        var updateLock = new object();
        var pendingCategoryNames = new Dictionary<int, string>();
        // 并发阶段只收集类型名，标签解析/落库统一放到 WhenAll 之后串行执行（与分类同一策略）。
        var pendingGenreNames = new Dictionary<int, List<string>>();

        // 配置了豆瓣 Cookie 时中文电影会走豆瓣（500ms 限流），并发不宜过高；否则 TMDB 可高并发
        var semaphore = new SemaphoreSlim(string.IsNullOrEmpty(cookie) ? 10 : 3);

        // 定时刷新进度（300ms 间隔，显示批量感）
        var total = needFetch.Count;
        using var progressTimer = new System.Timers.Timer(300);
        progressTimer.Elapsed += (_, _) =>
        {
            var d = Volatile.Read(ref done);
            var f = Volatile.Read(ref failed);
            var q = Volatile.Read(ref quotaSkipped);
            _mainWindow?.Dispatcher.BeginInvoke(() =>
                _mainWindow?.SetStatus(q > 0
                    ? string.Format(LanguageManager.GetString("Lib_FetchProgressQuota"), d, total, f, q)
                    : string.Format(LanguageManager.GetString("Lib_FetchProgress"), d, total, f), true));
        };
        progressTimer.Start();

        var tasks = needFetch.Select(async m =>
        {
            await semaphore.WaitAsync();
            MovieSearchResult? info = null;
            var source = "";
            try
            {
                var kw = DoubanApiClient.ExtractChineseKeyword(m.Title);
                var engHint = DoubanApiClient.ExtractEnglishHint(m.Title);
                var hasCookie = !string.IsNullOrEmpty(cookie);

                // 1) 已有豆瓣 ID：优先用 rexxar detail 端点补齐（该端点不受搜索配额限制）
                if (!string.IsNullOrEmpty(m.DoubanId))
                {
                    try
                    {
                        var douban = new DoubanApiClient();
                        info = await douban.GetDetailAsync(m.DoubanId);
                        if (info != null) source = "douban";
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }

                // 2) TMDB 主源（含匹配守卫）
                if (info == null)
                {
                    try
                    {
                        var tmdb = new TmdbApiClient(tmdbKey ?? "");
                        info = await TryFetchFromTmdbAsync(tmdb, m, engHint, kw);
                        if (info != null) source = "tmdb";
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }

                // 3) 豆瓣搜索兜底（TMDB 无结果或守卫不通过；搜索门控期间内部直接跳过）
                if (info == null && hasCookie)
                {
                    try
                    {
                        var douban = new DoubanApiClient();
                        info = await TryFetchFromDoubanAsync(douban, m, engHint);
                        if (info != null) source = "douban";
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                }
            }
            catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
            finally { semaphore.Release(); }

            if (info == null)
            {
                // 豆瓣处于 IP 门控暂停期：该片是「配额跳过」而非「未收录」，需要区分统计。
                if (DoubanApiClient.IsSearchSuspended) Interlocked.Increment(ref quotaSkipped);
                else Interlocked.Increment(ref failed);
                return;
            }

            // 清理 Synopsis 中的 HTML 标签
            if (!string.IsNullOrEmpty(info.Synopsis))
                info.Synopsis = TextCleaner.StripHtml(info.Synopsis);

            // 判断当前导演是否无效（日期、空值等）
            bool batchDirInvalid = string.IsNullOrEmpty(m.Director) ||
                Regex.IsMatch(m.Director ?? "", @"^\d{4}-\d{2}-\d{2}$") ||
                Regex.IsMatch(m.Director ?? "", @"^\d{4}$");
            var batchCleanedDir = MovieCreditCleaner.CleanDirector(TextCleaner.StripHtml(info.Director ?? ""));
            if (!string.IsNullOrEmpty(batchCleanedDir) && batchCleanedDir != m.Director) m.Director = batchCleanedDir;
            else if (batchDirInvalid && string.IsNullOrEmpty(batchCleanedDir)) m.Director = "";
            // 先清洗再比较（Synopsis 已在上面就地清洗过，可直比）：
            // 拿原始值比较、写入清洗值会让两者永远不等，每次批量刷新都重复判定为已更新。
            var batchCleanedCast = TextCleaner.StripHtml(info.Cast);
            if (!string.IsNullOrEmpty(batchCleanedCast) && batchCleanedCast != m.Cast) m.Cast = batchCleanedCast;
            var batchCleanedCountry = TextCleaner.StripHtml(info.Country);
            if (!string.IsNullOrEmpty(batchCleanedCountry) && batchCleanedCountry != m.Country) m.Country = batchCleanedCountry;
            if (!string.IsNullOrEmpty(info.Language) && info.Language != m.Language) m.Language = info.Language;
            if (!string.IsNullOrEmpty(info.Synopsis) && info.Synopsis != m.Synopsis) m.Synopsis = info.Synopsis;
            if (!string.IsNullOrEmpty(info.PosterUrl) && info.PosterUrl != m.PosterUrl)
            {
                m.PosterUrl = info.PosterUrl;
                try
                {
                    var posterBytes = await DownloadPosterAsync(m.Id, info.PosterUrl);
                    if (posterBytes != null) m.PosterData = posterBytes;
                }
                catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
            }
            if (info.Runtime.HasValue && info.Runtime != m.Runtime) m.Runtime = info.Runtime;
            if (info.Year > 0 && info.Year != m.Year) m.Year = info.Year;
            if (source == "douban" && !string.IsNullOrEmpty(info.ExternalId) && info.ExternalId != m.DoubanId) m.DoubanId = info.ExternalId;
            if (source == "tmdb" && !string.IsNullOrEmpty(info.ExternalId) && info.ExternalId != m.TmdbId) m.TmdbId = info.ExternalId;

            if (!string.IsNullOrEmpty(info.Country) && !m.CategoryId.HasValue)
            {
                var firstCountry = CountryNameHelper.FirstValid(info.Country);
                if (!string.IsNullOrEmpty(firstCountry) && CategoryNameValidator.IsValidCategoryName(firstCountry))
                {
                    // 并发阶段只记录国家名，写库统一放到 WhenAll 之后串行执行
                    lock (updateLock) { pendingCategoryNames[m.Id] = firstCountry; }
                }
            }

            // OMDb/TMDB/豆瓣的类型在此收集，稍后串行落成标签（存量影片打标通路）。
            if (info.Genres is { Count: > 0 })
            {
                var genres = info.Genres
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (genres.Count > 0)
                    lock (updateLock) { pendingGenreNames[m.Id] = genres; }
            }

            lock (updateLock) { updatedMovies.Add(m); }
            Interlocked.Increment(ref done);
        });

        await Task.WhenAll(tasks);
        progressTimer.Stop();

        // 串行解析去重后的国家名：并发阶段不碰数据库，避免 DbContext 并发与同名分类重复创建
        if (pendingCategoryNames.Count > 0)
        {
            var categoryIdByName = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var name in pendingCategoryNames.Values.Distinct())
            {
                try
                {
                    var category = await _categoryService.GetOrCreateByNameAsync(name);
                    categoryIdByName[name] = category.Id;
                }
                catch (Exception ex) { Log.Error(ex, $"批量分类创建失败: {name}"); }
            }
            foreach (var movie in updatedMovies)
            {
                if (pendingCategoryNames.TryGetValue(movie.Id, out var countryName) &&
                    categoryIdByName.TryGetValue(countryName, out var resolvedCategoryId))
                {
                    movie.CategoryId = resolvedCategoryId;
                }
            }
        }

        if (updatedMovies.Count > 0)
        {
            _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_SavingCount"), updatedMovies.Count), true);

            // 落库前再清洗一次（与旧实现逐字段一致，幂等）；海报缓存是「写文件」，与数据库无关
            foreach (var movie in updatedMovies)
            {
                movie.Director = MovieCreditCleaner.CleanDirector(movie.Director);
                movie.Cast = TextCleaner.StripHtml(movie.Cast);
                movie.Country = TextCleaner.StripHtml(movie.Country);
                movie.Synopsis = TextCleaner.StripHtml(movie.Synopsis);
                if (movie.PosterData != null)
                    EasyMovie.Client.Helpers.PosterCache.Save(movie.Id, movie.PosterData);
            }

            // 分批写入：每批一次事务 + 立即清空跟踪，避免逐部 FindAsync（N+1）与长事务独占写锁
            using var ctx = DbHelper.CreateContext();
            await MovieBatchUpdater.SaveFetchedAsync(
                ctx,
                updatedMovies,
                MovieBatchUpdater.DefaultBatchSize,
                (doneInSave, totalToSave) =>
                    _mainWindow?.Dispatcher.BeginInvoke(() =>
                        _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_SavingProgress"), doneInSave, totalToSave), true)));

            // 类型标签：影片字段落库后串行写入（GetOrCreateByNameAsync 自带进程内串行闸门）。
            // SetTagsAsync 是「替换」语义，这里先与既有标签取并集，避免覆盖用户手工标签。
            if (pendingGenreNames.Count > 0)
            {
                foreach (var (movieId, genreNames) in pendingGenreNames)
                {
                    try
                    {
                        var tagIds = new List<int>();
                        foreach (var genreName in genreNames)
                        {
                            try { tagIds.Add((await _tagService.GetOrCreateByNameAsync(genreName)).Id); }
                            catch (ArgumentException) { /* 非法类型名跳过 */ }
                        }
                        if (tagIds.Count == 0) continue;

                        var existingTags = await _tagService.GetTagsForMovieAsync(movieId);
                        var existingIds = existingTags.Select(t => t.Id).ToHashSet();
                        var mergedIds = existingIds.Concat(tagIds).Distinct().ToList();
                        if (mergedIds.Count > existingIds.Count)
                            await _movieService.SetTagsAsync(movieId, mergedIds);
                    }
                    catch (Exception ex) { Log.Error(ex, $"批量类型标签写入失败: MovieId={movieId}"); }
                }
            }
        }

        _mainWindow?.SetStatus(quotaSkipped > 0
            ? string.Format(LanguageManager.GetString("Lib_FetchDoneQuota"), done, failed, quotaSkipped)
            : string.Format(LanguageManager.GetString("Lib_FetchDone"), done, failed), false);
        await LoadMoviesAsync();
        await RefreshCategoryFilterAsync();
        }
        finally
        {
            _isFetchingAll = false;
            if (fetchBtn != null) fetchBtn.IsEnabled = true;
        }
    }

    
    
    
    private static async Task<MovieSearchResult?> TryFetchFromDoubanAsync(DoubanApiClient? douban, Movie m, string? engHint, CancellationToken ct = default)
    {
        if (douban == null) return null;
        try
        {
            // 构建搜索词列表：中文关键词、原始标题、英文提示
            var keywords = new List<string>();
            var chineseKw = DoubanApiClient.ExtractChineseKeyword(m.Title);
            if (!string.IsNullOrWhiteSpace(chineseKw)) keywords.Add(chineseKw);
            // 如果中文关键词太长，尝试缩短（取前8个字）
            if (!string.IsNullOrWhiteSpace(chineseKw) && chineseKw.Length > 8)
                keywords.Add(chineseKw.Substring(0, 8));
            if (!string.IsNullOrWhiteSpace(engHint) && !keywords.Contains(engHint)) keywords.Add(engHint);
            if (!keywords.Contains(m.Title)) keywords.Add(m.Title);

            foreach (var kw in keywords)
            {
                ct.ThrowIfCancellationRequested();
                var sr = await douban.SearchAsync(new MovieSearchRequest { Keyword = kw, Page = 1, PageSize = 5 }, ct);
                if (sr.Results.Count == 0) continue;

                MovieSearchResult? best = null;
                // 优先用英文标题匹配
                if (!string.IsNullOrEmpty(engHint))
                    foreach (var r in sr.Results)
                        if (!string.IsNullOrEmpty(r.OriginalTitle) && r.OriginalTitle.Contains(engHint, StringComparison.OrdinalIgnoreCase)) { best = r; break; }
                // 其次用年份匹配
                if (best == null && m.Year > 0)
                    best = sr.Results.FirstOrDefault(r => r.Year == m.Year);
                // 兜底取第一个
                best ??= sr.Results[0];

                var detail = await douban.GetDetailAsync(best.ExternalId ?? "", ct);
                return detail ?? best;
            }
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Error(ex, "TMDB 获取详情失败"); return null; }
    }

    private static async Task<MovieSearchResult?> TryFetchFromTmdbAsync(TmdbApiClient tmdb, Movie m, string? engHint, string? kw)
    {
        var rejections = new List<MovieTitleMatcher.Rejected>();
        try
        {
            var queries = new List<string>();
            if (!string.IsNullOrEmpty(engHint)) queries.Add(engHint);
            if (!string.IsNullOrEmpty(kw) && kw != engHint) queries.Add(kw);
            if (queries.Count == 0) queries.Add(m.Title);

            foreach (var q in queries)
            {
                var sr = await tmdb.SearchAsync(new MovieSearchRequest { Keyword = q, Page = 1, PageSize = 10 });
                if (sr.Results.Count == 0) continue;

                // 第一轮：标题/原名打分（阈值 0.60）。「包含关系且同年」仍需片长/导演/主演佐证；
                // 精确标题命中再做导演/原语言软校验，挡住同名不同片（Id 76《指尖》）。
                var ranked = MovieTitleMatcher.Rank(sr.Results, m.Title, m.Year, 10, null, rejections);
                var picked = await TryPickFromRankedAsync(tmdb, m, ranked, rejections);
                if (picked != null) { LogTmdbGuard(m, rejections, true); return picked; }

                // 第二轮（别名兜底）：仅在首轮没有任何合格候选时才额外请求 alternative_titles。
                // 取舍：用最多 3 次额外请求换召回，避免每部电影都无条件多打一轮 API。
                if (ranked.Count == 0)
                {
                    var aliases = await FetchTmdbAliasesAsync(tmdb, sr.Results, m.Year);
                    if (aliases.Count > 0)
                    {
                        var rankedWithAliases = MovieTitleMatcher.Rank(sr.Results, m.Title, m.Year, 10, aliases, rejections);
                        picked = await TryPickFromRankedAsync(tmdb, m, rankedWithAliases, rejections);
                        if (picked != null) { LogTmdbGuard(m, rejections, true); return picked; }
                    }
                }
            }
            LogTmdbGuard(m, rejections, false);
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "TMDB 获取详情失败");
            LogTmdbGuard(m, rejections, false);
            return null;
        }
    }

    /// <summary>按排名依次取详情并应用守卫；被拒候选写入 rejections 供汇总日志。</summary>
    private static async Task<MovieSearchResult?> TryPickFromRankedAsync(
        TmdbApiClient tmdb, Movie m, IReadOnlyList<MovieTitleMatcher.Candidate> ranked,
        List<MovieTitleMatcher.Rejected> rejections)
    {
        foreach (var candidate in ranked)
        {
            var detail = await tmdb.GetDetailAsync(candidate.Result.ExternalId ?? "");
            var yearDiff = m.Year > 0 && candidate.Result.Year > 0 ? Math.Abs(candidate.Result.Year - m.Year) : 0;

            if (candidate.NeedsEvidence)
            {
                if (detail == null || !MovieTitleMatcher.MetadataOverlap(
                        detail.Runtime, detail.Director, detail.Cast, m.Runtime, m.Director, m.Cast))
                {
                    rejections.Add(new MovieTitleMatcher.Rejected(
                        candidate.Result.Title ?? "", candidate.Result.ExternalId, candidate.Score, yearDiff,
                        "包含同年缺佐证"));
                    continue;
                }
            }
            else if (candidate.Exact)
            {
                var reason = MovieTitleMatcher.ExactMismatchReason(
                    m.Runtime, m.Director, m.Language,
                    detail?.Runtime, detail?.Director, detail?.OriginalLanguage);
                if (reason != null)
                {
                    rejections.Add(new MovieTitleMatcher.Rejected(
                        candidate.Result.Title ?? "", candidate.Result.ExternalId, candidate.Score, yearDiff, reason));
                    continue;
                }
            }
            return detail ?? candidate.Result;
        }
        return null;
    }

    /// <summary>拉取前 3 条同年候选的 TMDB 别名（首轮无合格候选时才调用）。</summary>
    private static async Task<Dictionary<string, IReadOnlyList<string>>> FetchTmdbAliasesAsync(
        TmdbApiClient tmdb, List<MovieSearchResult> results, int year)
    {
        var dict = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var r in results.Take(3))
        {
            if (year > 0 && r.Year > 0 && Math.Abs(r.Year - year) > 1) continue;
            if (string.IsNullOrEmpty(r.ExternalId) || dict.ContainsKey(r.ExternalId)) continue;
            var alts = await tmdb.GetAlternativeTitlesAsync(r.ExternalId);
            if (alts.Count > 0) dict[r.ExternalId] = alts;
        }
        return dict;
    }

    /// <summary>每部电影最多一条守卫汇总日志（Info=有拒绝但仍命中；Warn=全部拒绝）。</summary>
    private static void LogTmdbGuard(Movie m, List<MovieTitleMatcher.Rejected> rejections, bool accepted)
    {
        if (rejections.Count == 0)
        {
            if (!accepted) Log.Information($"TMDB 守卫：本地《{m.Title}》({m.Year}) 无候选");
            return;
        }
        // 优先展示软校验/缺佐证/相似度不足，年份超容差排最后（最常见、信息量最低）
        var lines = rejections
            .GroupBy(r => (r.ExternalId ?? "") + "|" + r.Reason)
            .Select(g => g.First())
            .OrderBy(r => ReasonPriority(r.Reason))
            .ThenByDescending(r => r.Score)
            .Take(6)
            .Select(r => $"《{r.Title}》id={r.ExternalId} 相似度={r.Score:0.00} 年差={r.YearDiff} 原因={r.Reason}");
        var text = string.Join("；", lines);
        if (accepted)
            Log.Information($"TMDB 守卫：本地《{m.Title}》({m.Year}) 拒绝 {rejections.Count} 条 → {text}");
        else
            Log.Warning($"TMDB 守卫：本地《{m.Title}》({m.Year}) 全部拒绝 {rejections.Count} 条 → {text}");
    }

    private static int ReasonPriority(string reason)
        => reason.StartsWith("软校验", StringComparison.Ordinal) ? 0
            : reason.Contains("缺佐证", StringComparison.Ordinal) ? 1
            : reason.Contains("相似度", StringComparison.Ordinal) ? 2
            : 3;
    private async void FirstPage_Click(object sender, RoutedEventArgs e) { if (_filterState.CanGoPrev) { _filterState.GoToFirst(); await LoadMoviesAsync(); } }
    private async void PrevPage_Click(object sender, RoutedEventArgs e) { if (_filterState.CanGoPrev) { _filterState.GoToPrev(); await LoadMoviesAsync(); } }
    private async void NextPage_Click(object sender, RoutedEventArgs e) { if (_filterState.CanGoNext) { _filterState.GoToNext(); await LoadMoviesAsync(); } }
    private async void LastPage_Click(object sender, RoutedEventArgs e) { if (_filterState.CanGoNext) { _filterState.GoToLast(); await LoadMoviesAsync(); } }

    private void PageJumpBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !int.TryParse(e.Text, out _);
    }

    private async void PageJumpBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { await JumpToPage(); e.Handled = true; }
    }

    private async void PageJumpBtn_Click(object sender, RoutedEventArgs e) { await JumpToPage(); }

    private async Task JumpToPage()
    {
        if (int.TryParse(PageJumpBox.Text, out var page))
        {
            _filterState.GoToPage(page);
            PageJumpBox.Text = string.Empty;
            await LoadMoviesAsync();
        }
    }

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mp4",".mkv",".avi",".mov",".wmv",".flv",".webm",".m4v",".mpg",".mpeg",".ts",".rmvb" };

    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = LanguageManager.GetString("Msg_SelectFolder") };
            string? path = null;
            try { if (dlg.ShowDialog() == true) path = dlg.FolderName; } catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) { AppMessageBox.ShowInfo(LanguageManager.GetString("Movie_InvalidFolder")); return; }

            _mainWindow?.SetStatus(LanguageManager.GetString("Movie_FetchingBatch"), true);
            var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories).Where(f => VideoExts.Contains(Path.GetExtension(f))).ToList();
            var addedIds = new List<int>();

            // 阶段1: 快速导入所有文件 (跳过已存在的)
            // 只需要 FilePath 一列做去重，不要改回 GetAllAsync()（会连全库海报一起读进来）
            var existingPaths = await new MovieBootstrapService(_context).GetExistingFilePathsAsync();
            for (int i = 0; i < files.Count; i++)
            {
                if (existingPaths.Contains(files[i])) { _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_ImportSkipped"), i + 1, files.Count, Path.GetFileName(files[i])), true); continue; }
                _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_ImportFileProgress"), i + 1, files.Count, Path.GetFileName(files[i])), true);
                try
                {
                    var (title, year) = new FolderImportService().ParseFileName(files[i]);
                    var m = await _movieService.AddAsync(new Movie { Title = title, Year = year ?? 0, FilePath = files[i], CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
                    addedIds.Add(m.Id);
                    // 从黑名单中移除（用户手动导入）
                    AppSettings.UnmarkFileDeleted(files[i]);
                }
                catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
            }

            // 刷新列表让用户看到
            await LoadMoviesAsync();
            await RefreshCategoryFilterAsync();

            // 阶段2: 逐个获取豆瓣信息
            if (addedIds.Count > 0)
            {
                var tmdbKey = EasyMovie.Core.AppSettings.TmdbApiKey;
                var douban = new DoubanApiClient();
                var maoyan = new EasyMovie.Tools.MovieApi.MaoyanApiClient();
                var tmdb = new TmdbApiClient(tmdbKey ?? "");
                // 猫眼优先 -> 豆瓣 -> TMDB
                var api = new MovieApiService(maoyan, tmdb);
                var done = 0;
                foreach (var id in addedIds)
                {
                    var m = await _movieService.GetByIdAsync(id);
                    if (m == null || string.IsNullOrWhiteSpace(m.Title)) { done++; continue; }
                    _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_FetchInfoProgress"), ++done, addedIds.Count, m.Title), true);
                    try
                    {
                        var sr = await api.SearchAsync(m.Title, 1, 1);
                        if (sr.Results.Count > 0)
                        {
                            var info = await api.GetDetailAsync(sr.Results[0].ExternalId ?? "", sr.Results[0].Source) ?? sr.Results[0];
                            if (!string.IsNullOrEmpty(info.Director)) m.Director = MovieCreditCleaner.CleanDirector(TextCleaner.StripHtml(info.Director));
                            if (!string.IsNullOrEmpty(info.Cast)) m.Cast = TextCleaner.StripHtml(info.Cast);
                            if (!string.IsNullOrEmpty(info.Country)) m.Country = TextCleaner.StripHtml(info.Country);
                            if (!string.IsNullOrEmpty(info.Synopsis)) m.Synopsis = TextCleaner.StripHtml(info.Synopsis);
                            if (!string.IsNullOrEmpty(info.PosterUrl))
                            {
                                m.PosterUrl = info.PosterUrl;
                                try
                                {
                                    var posterBytes = await DownloadPosterAsync(m.Id, info.PosterUrl);
                                    if (posterBytes != null) m.PosterData = posterBytes;
                                }
                                catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                            }
                            if (info.Runtime.HasValue) m.Runtime = info.Runtime;
                            if (info.Year > 0 && m.Year == 0) m.Year = info.Year;
                            if (info.Source == "douban") m.DoubanId = info.ExternalId;
                            else if (info.Source == "tmdb") m.TmdbId = info.ExternalId;

                            if (!string.IsNullOrEmpty(info.Country) && !m.CategoryId.HasValue)
                            {
                                var firstCountry = CountryNameHelper.FirstValid(info.Country);
                                if (!string.IsNullOrEmpty(firstCountry) && CategoryNameValidator.IsValidCategoryName(firstCountry))
                                {
                                    try { var category = await _categoryService.GetOrCreateByNameAsync(firstCountry); m.CategoryId = category.Id; } catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                                }
                            }

                            await _movieService.UpdateAsync(m);
                            await LoadMoviesAsync(); // 每部更新后立即刷新列表
                        }
                    }
                    catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
                    await Task.Delay(600);
                }
            }

            await RefreshCategoryFilterAsync();
            _mainWindow?.ClearStatus();
        }
        catch (Exception ex) { _mainWindow?.ClearStatus(); AppMessageBox.ShowError(string.Format(LanguageManager.GetString("Msg_ImportFailed"), ex.Message)); }
    }

    private List<Movie> GetSelectedMovies()
    {
        if (_filterState.ViewMode == ViewMode.Card)
        {
            return _cardMovies?.Where(m => _selectedCardIds.Contains(m.Id)).ToList() ?? new List<Movie>();
        }
        if (_filterState.ViewMode == ViewMode.Poster)
        {
            return PosterWall.SelectedItems.Cast<Movie>().ToList();
        }
        return MovieDataGrid.SelectedItems.Cast<Movie>().ToList();
    }

    private readonly HashSet<int> _selectedCardIds = new();
    private List<Movie>? _cardMovies;

    private void UpdateBatchPanel()
    {
        var selected = GetSelectedMovies();
        if (selected.Count >= 2)
        {
            BatchEditPanel.Visibility = Visibility.Visible;
            PaginationBorder.Visibility = Visibility.Collapsed;
            BatchCountText.Text = string.Format(LanguageManager.GetString("MovieLib_BatchSelected"), selected.Count);
        }
        else
        {
            BatchEditPanel.Visibility = Visibility.Collapsed;
            PaginationBorder.Visibility = Visibility.Visible;
        }
    }

    private void BatchPanelClose_Click(object sender, RoutedEventArgs e)
    {
        BatchEditPanel.Visibility = Visibility.Collapsed;
        PaginationBorder.Visibility = Visibility.Visible;
        BatchTagCombo.SelectedIndex = 0;
        BatchTagModeCombo.SelectedIndex = 0;
        BatchCollectionCombo.SelectedIndex = 0;
        if (_filterState.ViewMode != ViewMode.Card && _filterState.ViewMode != ViewMode.Poster)
            MovieDataGrid.SelectedItems.Clear();
        else if (_filterState.ViewMode == ViewMode.Poster)
            PosterWall.SelectedItems.Clear();
        else
            _selectedCardIds.Clear();
    }

    private async void BatchApply_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedMovies();
        if (selected.Count == 0)
        {
            AppMessageBox.ShowInfo(LanguageManager.GetString("MovieLib_BatchNoSelection"));
            return;
        }

        int? categoryId = null;
        if (BatchCategoryCombo.SelectedItem is ComboBoxItem catItem && catItem.Tag is int cid)
            categoryId = cid;

        WatchStatus? status = null;
        if (BatchStatusCombo.SelectedItem is ComboBoxItem stItem && stItem.Tag is string st && !string.IsNullOrEmpty(st))
            status = st switch { "NotWatched" => WatchStatus.NotWatched, "WantToWatch" => WatchStatus.WantToWatch, "Watched" => WatchStatus.Watched, _ => null };

        int? rating = null;
        if (BatchRatingCombo.SelectedItem is ComboBoxItem rtItem && rtItem.Tag is string rt && int.TryParse(rt, out var rv))
            rating = rv;

        bool? favorite = null;
        if (BatchFavoriteCombo.SelectedItem is ComboBoxItem favItem && favItem.Tag is string fav && bool.TryParse(fav, out var fv))
            favorite = fv;

        int? tagId = null;
        if (BatchTagCombo.SelectedItem is ComboBoxItem tagItem && tagItem.Tag is int tid) tagId = tid;
        string? tagMode = BatchTagModeCombo.SelectedItem is ComboBoxItem tmItem && tmItem.Tag is string tm ? tm : null;

        int? collectionId = null;
        bool collectionRemove = false;
        if (BatchCollectionCombo.SelectedItem is ComboBoxItem colItem && colItem.Tag is string colTag)
        {
            if (colTag == "remove") collectionRemove = true;
            else if (int.TryParse(colTag, out var colIdVal)) collectionId = colIdVal;
        }

        foreach (var m in selected)
        {
            if (categoryId.HasValue) m.CategoryId = categoryId;
            if (status.HasValue) m.WatchStatus = status.Value;
            if (rating.HasValue) m.Rating = rating.Value;
            if (favorite.HasValue) m.IsFavorite = favorite.Value;
            if (collectionRemove) m.CollectionId = null;
            else if (collectionId.HasValue) m.CollectionId = collectionId.Value;
        }

        // ⚠️ 上面的内存改动**不会**落库：selected 来自 MovieRepository.SearchAsync（AsNoTracking），
        // 与 _context 之间没有变更跟踪关系，SaveChanges 看不见它们——批量改分类/状态/评分/收藏/合集
        // 曾长期静默失效（只有下面标签那段因为显式 Add/RemoveRange 才生效）。
        // 改用「桩实体 + 逐列 IsModified」写回：不回读整行（含 86KB PosterData），
        // 也不会像 Movies.Update(全实体) 那样把 MovieTags/Category 导航图一并标脏。
        foreach (var m in selected)
        {
            var stub = new Movie { Id = m.Id };
            _context.Movies.Attach(stub);
            var entry = _context.Entry(stub);
            if (categoryId.HasValue)
            {
                stub.CategoryId = categoryId;
                entry.Property(x => x.CategoryId).IsModified = true;
            }
            if (status.HasValue)
            {
                stub.WatchStatus = status.Value;
                entry.Property(x => x.WatchStatus).IsModified = true;
            }
            if (rating.HasValue)
            {
                stub.Rating = rating.Value;
                entry.Property(x => x.Rating).IsModified = true;
            }
            if (favorite.HasValue)
            {
                stub.IsFavorite = favorite.Value;
                entry.Property(x => x.IsFavorite).IsModified = true;
            }
            if (collectionRemove || collectionId.HasValue)
            {
                stub.CollectionId = collectionRemove ? null : collectionId;
                entry.Property(x => x.CollectionId).IsModified = true;
            }
        }

        if (tagId.HasValue && tagMode != null)
        {
            foreach (var m in selected)
            {
                if (tagMode == "add")
                {
                    bool has = await _context.MovieTags.AnyAsync(mt => mt.MovieId == m.Id && mt.TagId == tagId.Value);
                    if (!has) _context.MovieTags.Add(new MovieTag { MovieId = m.Id, TagId = tagId.Value });
                }
                else if (tagMode == "remove")
                {
                    // AsNoTracking：查出即删，不需要变更跟踪（否则每条 MovieTag 会被长期
                    // 存活的 _context 一直钉住）。RemoveRange 对未跟踪实体会自动以 Deleted 附上。
                    var existing = await _context.MovieTags
                        .AsNoTracking()
                        .Where(mt => mt.MovieId == m.Id && mt.TagId == tagId.Value)
                        .ToListAsync();
                    _context.MovieTags.RemoveRange(existing);
                }
            }
        }

        await _context.SaveChangesAsync();
        // _context 是随 View 长期存活的实例：写完后清掉变更跟踪，避免 Added/Modified 实体
        // （尤其带 86KB PosterData 的 Movie）在整个会话里被一直钉在内存里。
        _context.ChangeTracker.Clear();
        AppMessageBox.ShowInfo(string.Format(LanguageManager.GetString("MovieLib_BatchApplied"), selected.Count));

        BatchCategoryCombo.SelectedIndex = 0;
        BatchStatusCombo.SelectedIndex = 0;
        BatchRatingCombo.SelectedIndex = 0;
        BatchFavoriteCombo.SelectedIndex = 0;
        BatchTagCombo.SelectedIndex = 0;
        BatchTagModeCombo.SelectedIndex = 0;
        BatchCollectionCombo.SelectedIndex = 0;
        BatchEditPanel.Visibility = Visibility.Collapsed;

        await LoadMoviesAsync();
        await RefreshCategoryFilterAsync();
    }

    private async void BatchDelete_Click(object sender, RoutedEventArgs e)
        => await DeleteSelectedMoviesAsync();

    /// <summary>
    /// 批量删除选中影片的核心逻辑。抽成无参方法，使 XAML 事件入口 <see cref="BatchDelete_Click"/>
    /// 与内部直接调用（<see cref="DeleteSelectedMovie"/> 的多选分支）共用同一实现——
    /// 避免为复用而向 WPF 事件形参强塞 null（既误导可空分析、也掩盖真实调用意图）。
    /// </summary>
    private async Task DeleteSelectedMoviesAsync()
    {
        var selected = GetSelectedMovies();
        if (selected.Count == 0)
        {
            AppMessageBox.ShowInfo(LanguageManager.GetString("MovieLib_BatchNoSelection"));
            return;
        }

        if (!AppMessageBox.Confirm(
            string.Format(LanguageManager.GetString("MovieLib_BatchConfirmDelete"), selected.Count),
            "")) return;

        // 记录已删除的文件路径，防止重新导入
        foreach (var m in selected)
        {
            if (m.FilePath != null)
                AppSettings.MarkFileDeleted(m.FilePath);
        }

        _context.Movies.RemoveRange(selected);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        foreach (var m in selected) EasyMovie.Client.Helpers.PosterCache.Delete(m.Id); // 清理孤儿海报磁盘缓存
        AppMessageBox.ShowInfo(string.Format(LanguageManager.GetString("MovieLib_BatchDeleted"), selected.Count));
        BatchEditPanel.Visibility = Visibility.Collapsed;
        await LoadMoviesAsync();
        await RefreshCategoryFilterAsync();
    }

    private void BatchSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_filterState.ViewMode == ViewMode.Poster)
        {
            PosterWall.SelectAll();
        }
        else if (_filterState.ViewMode != ViewMode.Card)
        {
            MovieDataGrid.SelectAll();
        }
        else
        {
            if (_cardMovies != null)
                foreach (var m in _cardMovies)
                    _selectedCardIds.Add(m.Id);
            UpdateBatchPanel();
        }
    }

    public void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public async Task SelectMovieById(int movieId)
    {
        // 首先尝试在当前列表中查找电影并选中
        if (MovieDataGrid.ItemsSource is List<Movie> movies)
        {
            var target = movies.FirstOrDefault(m => m.Id == movieId);
            if (target != null)
            {
                MovieDataGrid.SelectedItem = target;
                MovieDataGrid.ScrollIntoView(target);
                return;
            }
        }

        // 如果不在当前页，通过 DataContext 获取完整电影信息，然后搜索
        try
        {
            using var ctx = DbHelper.CreateContext();
            var movie = await ctx.Movies.FindAsync(movieId);
            if (movie != null)
            {
                SearchBox.Text = movie.Title;
            }
        }
        catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
    }

    public void AddNewMovie() => OpenDetailView(0);

    public async Task DeleteSelectedMovie()
    {
        var selected = GetSelectedMovies();
        if (selected.Count == 0) return;
        try
        {
            if (selected.Count == 1)
            {
                if (AppMessageBox.Confirm(LanguageManager.GetString("Msg_ConfirmDelete"), LanguageManager.GetString("Msg_Confirm")))
                {
                    // 先捕获再判空：`selected[0]` 是索引器再求值，编译器无法把上一行的判空结论复用到下一行。
                    var singlePath = selected[0].FilePath;
                    if (singlePath != null)
                        AppSettings.MarkFileDeleted(singlePath);
                    await _movieService.DeleteAsync(selected[0].Id);
                    EasyMovie.Client.Helpers.PosterCache.Delete(selected[0].Id);
                    await LoadMoviesAsync();
                    await RefreshCategoryFilterAsync();
                }
            }
            else
            {
                await DeleteSelectedMoviesAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "删除电影失败");
            _mainWindow?.SetStatus(string.Format(LanguageManager.GetString("Lib_DeleteFailedStatus"), ex.Message));
        }
    }

    public void OpenSelectedMovieDetail()
    {
        var selected = GetSelectedMovies();
        if (selected.Count == 1) OpenDetailView(selected[0].Id);
    }

    public async Task RefreshData()
    {
        _filterState.ResetToFirstPage();
        await LoadMoviesAsync();
        await RefreshCategoryFilterAsync();
    }

    public void SelectAllMovies()
    {
        if (_filterState.ViewMode == ViewMode.Poster) PosterWall.SelectAll();
        else if (_filterState.ViewMode != ViewMode.Card) MovieDataGrid.SelectAll();
        else
        {
            if (_cardMovies != null)
                foreach (var m in _cardMovies)
                    _selectedCardIds.Add(m.Id);
            UpdateBatchPanel();
        }
    }

    public void DeselectAll()
    {
        if (_filterState.ViewMode == ViewMode.Poster) PosterWall.SelectedItems.Clear();
        else if (_filterState.ViewMode != ViewMode.Card) MovieDataGrid.SelectedItems.Clear();
        else { _selectedCardIds.Clear(); UpdateBatchPanel(); }
        _mainWindow?.ShowMovieDetail(null);
    }

    public async Task CycleView()
    {
        _filterState.CycleViewMode();

        UpdateViewButtons();
        if (_filterState.ViewMode == ViewMode.Collection) await LoadCollectionViewAsync();
        else await LoadMoviesAsync();
    }

    private async Task LoadCollectionViewAsync()
    {
        MovieDataGrid.Visibility = Visibility.Collapsed;
        CardList.Visibility = Visibility.Collapsed;
        PosterWall.Visibility = Visibility.Collapsed;
        EmptyLabel.Visibility = Visibility.Collapsed;
        CollectionScrollViewer.Visibility = Visibility.Visible;
        PaginationBorder.Visibility = Visibility.Collapsed;

        CollectionPanel.Children.Clear();

        var backBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var backBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("MaterialDesignFlatButton"),
            Content = LanguageManager.GetString("Collection_BackToList"),
            Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        backBtn.Click += async (s, e) => { _filterState.SetTable(); UpdateViewButtons(); await LoadMoviesAsync(); };
        backBar.Children.Add(backBtn);
        CollectionPanel.Children.Add(backBar);

        var collections = await _collectionService.GetAllWithMoviesAsync();

        if (collections.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = LanguageManager.GetString("Collection_Empty"),
                FontSize = 14,
                Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 16)
            };
            CollectionPanel.Children.Add(emptyText);
        }

        if (collections.Count == 0) return;

        foreach (var col in collections)
        {
            var card = new Border
            {
                Background = SafeFindBrush("MaterialDesignCardBackground", Color.FromRgb(45, 45, 45)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var stack = new StackPanel();

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titlePanel = new StackPanel { Orientation = Orientation.Horizontal };
            titlePanel.Children.Add(new PackIcon { Kind = PackIconKind.FolderStar, Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(121, 134, 203)) });
            titlePanel.Children.Add(new TextBlock { Text = col.Name, FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Foreground = SafeFindBrush("MaterialDesignBody", Colors.White) });
            titlePanel.Children.Add(new TextBlock { Text = $" ({col.Movies.Count})", FontSize = 13, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
            Grid.SetColumn(titlePanel, 0);
            header.Children.Add(titlePanel);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var editBtn = new Button { Style = (Style)Application.Current.FindResource("MaterialDesignIconForegroundButton"), Tag = col.Id, ToolTip = LanguageManager.GetString("Collection_Edit"), Width = 28, Height = 28 };
            editBtn.Content = new PackIcon { Kind = PackIconKind.Pencil, Width = 16, Height = 16 };
            editBtn.Click += EditCollection_Click;
            btnPanel.Children.Add(editBtn);

            var deleteBtn = new Button { Style = (Style)Application.Current.FindResource("MaterialDesignIconForegroundButton"), Tag = col.Id, ToolTip = LanguageManager.GetString("Collection_Delete"), Width = 28, Height = 28, Margin = new Thickness(4, 0, 0, 0) };
            deleteBtn.Content = new PackIcon { Kind = PackIconKind.Delete, Width = 16, Height = 16 };
            deleteBtn.Click += DeleteCollection_Click;
            btnPanel.Children.Add(deleteBtn);

            Grid.SetColumn(btnPanel, 1);
            header.Children.Add(btnPanel);

            stack.Children.Add(header);

            if (!string.IsNullOrEmpty(col.Description))
                stack.Children.Add(new TextBlock { Text = col.Description, FontSize = 12, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)), Margin = new Thickness(0, 4, 0, 8), TextWrapping = TextWrapping.Wrap });

            var movieWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var movie in col.Movies)
            {
                var movieCard = BuildCollectionMovieCard(movie, col.Id);
                movieWrap.Children.Add(movieCard);
            }

            var addMovieBtn = new Border
            {
                Width = 120, Height = 170, Margin = new Thickness(6),
                Background = SafeFindBrush("MaterialDesignCardBackground", Color.FromRgb(45, 45, 45)),
                CornerRadius = new CornerRadius(8),
                BorderBrush = SafeFindBrush("MaterialDesignDivider", Color.FromRgb(80, 80, 80)),
                BorderThickness = new Thickness(1, 1, 1, 1),
                Cursor = Cursors.Hand,
                Tag = col.Id
            };
            var addStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            addStack.Children.Add(new PackIcon { Kind = PackIconKind.Plus, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)) });
            addStack.Children.Add(new TextBlock { Text = LanguageManager.GetString("Collection_AddMovie"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)), Margin = new Thickness(0, 4, 0, 0) });
            addMovieBtn.Child = addStack;
            addMovieBorder_MouseLeftButtonUp(addMovieBtn, col.Id);
            movieWrap.Children.Add(addMovieBtn);

            stack.Children.Add(movieWrap);
            card.Child = stack;
            CollectionPanel.Children.Add(card);
        }

        var addColBtn = new Button
        {
            Content = LanguageManager.GetString("Collection_AddNew"),
            Style = (Style)Application.Current.FindResource("MaterialDesignRaisedButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        addColBtn.Click += AddCollection_Click;
        CollectionPanel.Children.Add(addColBtn);
    }

    private void addMovieBorder_MouseLeftButtonUp(Border border, int collectionId)
    {
        border.MouseLeftButtonUp += async (s, e) =>
        {
            var dlg = new AddMovieToCollectionDialog(collectionId, _context)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() == true)
                await LoadCollectionViewAsync();
        };
    }

    private Border BuildCollectionMovieCard(Movie movie, int collectionId)
    {
        var card = new Border
        {
            Width = 120, Height = 170, Margin = new Thickness(6),
            Background = SafeFindBrush("MaterialDesignCardBackground", Color.FromRgb(45, 45, 45)),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            Tag = movie.Id
        };

        var grid = new Grid();

        if (movie.PosterData is { Length: > 0 })
        {
            try
            {
                var img = new Image { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Center };
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(movie.PosterData); bmp.EndInit(); bmp.Freeze();
                img.Source = bmp;
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                grid.Children.Add(img);
            }
            catch (Exception ex) { Log.Error(ex, "MovieListView 操作异常"); }
        }

        if (grid.Children.Count == 0)
        {
            var ph = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Background = SafeFindBrush("MaterialDesignDivider", Color.FromRgb(48, 48, 48)) };
            ph.Children.Add(new PackIcon { Kind = PackIconKind.MovieOpen, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Foreground = SafeFindBrush("MaterialDesignHintForeground", Color.FromRgb(117, 117, 117)) });
            grid.Children.Add(ph);
        }

        // 播放按钮叠加层
        if (!string.IsNullOrEmpty(movie.FilePath))
        {
            var playBg = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0));
            var playBgHover = new SolidColorBrush(Color.FromArgb(220, 121, 134, 203));
            var playOverlay = new Border
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Width = 36, Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = playBg,
                Cursor = Cursors.Hand,
                RenderTransform = new ScaleTransform(1, 1),
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var playIcon = new PackIcon { Kind = PackIconKind.Play, Width = 18, Height = 18, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var playContainer = new Grid();
            playContainer.Children.Add(playIcon);
            playOverlay.Child = playContainer;
            playOverlay.MouseEnter += (s, e) => { playOverlay.Background = playBgHover; playOverlay.RenderTransform = new ScaleTransform(1.15, 1.15); };
            playOverlay.MouseLeave += (s, e) => { playOverlay.Background = playBg; playOverlay.RenderTransform = new ScaleTransform(1, 1); };
            playOverlay.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                VideoPlayerHelper.Play(movie);
            };
            grid.Children.Add(playOverlay);
        }

        var infoBar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(6, 4, 6, 4) };
        var gradBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        gradBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        gradBrush.GradientStops.Add(new GradientStop(Color.FromArgb(200, 0, 0, 0), 1));
        infoBar.Background = gradBrush;
        var infoStack = new StackPanel();
        infoStack.Children.Add(new TextBlock { Text = movie.Title, FontSize = 11, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        if (movie.Year > 0) infoStack.Children.Add(new TextBlock { Text = movie.Year.ToString(), FontSize = 10, Foreground = ColorToBrush(Color.FromArgb(187, 255, 255, 255)) });
        infoBar.Child = infoStack;
        grid.Children.Add(infoBar);

        var removeBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("MaterialDesignIconForegroundButton"),
            Width = 22, Height = 22,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 2, 0),
            Tag = (movie.Id, collectionId),
            ToolTip = LanguageManager.GetString("Collection_RemoveMovie")
        };
        removeBtn.Content = new PackIcon { Kind = PackIconKind.Close, Width = 12, Height = 12 };
        removeBtn.Click += RemoveMovieFromCollection_Click;
        grid.Children.Add(removeBtn);

        card.Child = grid;
        card.MouseLeftButtonUp += (s, e) =>
        {
            if (e.Handled) return;
            _mainWindow?.ShowMovieDetail(movie);
        };

        return card;
    }

    private async void RemoveMovieFromCollection_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button btn && btn.Tag is ValueTuple<int, int> tuple)
        {
            await _collectionService.RemoveMovieFromCollectionAsync(tuple.Item1);
            await LoadCollectionViewAsync();
        }
    }

    private async void AddCollection_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new CollectionEditDialog()
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() == true)
        {
            await _collectionService.AddAsync(new MovieCollection { Name = dlg.CollectionName, Description = dlg.CollectionDescription });
            await LoadCollectionViewAsync();
        }
    }

    private async void EditCollection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int id) return;
        var col = await _collectionService.GetByIdAsync(id);
        if (col == null) return;
        var dlg = new CollectionEditDialog(col)
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() == true)
        {
            col.Name = dlg.CollectionName;
            col.Description = dlg.CollectionDescription;
            await _collectionService.UpdateAsync(col);
            await LoadCollectionViewAsync();
        }
    }

    private async void DeleteCollection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int id) return;
        if (!AppMessageBox.Confirm(LanguageManager.GetString("Collection_ConfirmDelete"), LanguageManager.GetString("Msg_Confirm"))) return;
        await _collectionService.DeleteAsync(id);
        await LoadCollectionViewAsync();
    }

    public void CloseDetailPanel()
    {
        _mainWindow?.ShowMovieDetail(null);
    }

    private void PopulateBatchCategoryCombo(List<Category> categories)
    {
        BatchCategoryCombo.Items.Clear();
        BatchCategoryCombo.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_BatchNoChange"), Tag = "" });
        foreach (var cat in categories)
            BatchCategoryCombo.Items.Add(new ComboBoxItem { Content = cat.Name, Tag = cat.Id });
        BatchCategoryCombo.SelectedIndex = 0;
        _ = PopulateBatchTagAndCollectionCombosAsync();
    }

    private async Task PopulateBatchTagAndCollectionCombosAsync()
    {
        try
        {
            var tags = await _tagService.GetAllAsync();
            Dispatcher.Invoke(() =>
            {
                BatchTagCombo.Items.Clear();
                BatchTagCombo.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_BatchNoChange"), Tag = "" });
                foreach (var t in tags)
                    BatchTagCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                BatchTagCombo.SelectedIndex = 0;
                BatchTagModeCombo.SelectedIndex = 0;
            });

            var collections = await _collectionService.GetAllAsync();
            Dispatcher.Invoke(() =>
            {
                BatchCollectionCombo.Items.Clear();
                BatchCollectionCombo.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_BatchNoChange"), Tag = "" });
                foreach (var c in collections)
                    BatchCollectionCombo.Items.Add(new ComboBoxItem { Content = c.Name, Tag = c.Id });
                BatchCollectionCombo.Items.Add(new ComboBoxItem { Content = LanguageManager.GetString("MovieLib_BatchCollectionRemove"), Tag = "remove" });
                BatchCollectionCombo.SelectedIndex = 0;
            });
        }
        catch (Exception ex) { Log.Error(ex, "MovieListView 批量标签/合集填充失败"); }
    }
}
