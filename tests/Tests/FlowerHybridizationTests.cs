using NUnit.Framework;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using XXB.Core.Flowers;
using XXB.Desktop;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;
using XXB.Desktop.Views;

[TestFixture]
[Category("Unit")]
public sealed class FlowerHybridizationCalculatorTests
{
    [Test]
    [Apartment(ApartmentState.STA)]
    public void FlowerIconsAndManifestAreCopiedToApplicationOutput()
    {
        var assetDirectory = Path.Combine(AppContext.BaseDirectory, "assets", "flowers");
        var manifestPath = Path.Combine(assetDirectory, "manifest.json");
        Assert.That(File.Exists(manifestPath), Is.True, "The flower manifest must be in the app output.");

        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var flowers = manifest.RootElement.GetProperty("flowers").EnumerateArray().ToArray();
        Assert.That(flowers.Length, Is.EqualTo(87));
        foreach (var flower in flowers)
        {
            var fileName = flower.GetProperty("file").GetString();
            Assert.That(fileName, Is.Not.Null.And.Not.Empty);
            Assert.That(File.Exists(Path.Combine(assetDirectory, fileName!)), Is.True, fileName);
        }

        foreach (var item in FlowerHybridizationRules.Recipes
            .SelectMany(recipe => new[]
            {
                (recipe.Family, recipe.ParentA),
                (recipe.Family, recipe.ParentB),
                (recipe.Family, recipe.Result)
            })
            .Distinct())
        {
            var fileName = FlowerIconCatalog.GetFileName(item.Family, item.Item2);
            Assert.That(fileName, Is.Not.Null);
            Assert.That(File.Exists(Path.Combine(assetDirectory, fileName!)), Is.True, fileName);
        }

        var resolvedPath = FlowerIconCatalog.Resolve(
            FlowerFamilyId.Daisy,
            FlowerColorId.White).ImagePath;
        Assert.That(resolvedPath, Is.EqualTo(Path.Combine(assetDirectory, "white-daisy.webp")));
    }

    [Test]
    public void AlternatingTwoByTwoDoesNotCountWhenEveryCrossCellIsOccupied()
    {
        FlowerPlant?[] plants =
        [
            new(FlowerFamilyId.Daisy, FlowerColorId.White), new(FlowerFamilyId.Daisy, FlowerColorId.Yellow),
            new(FlowerFamilyId.Daisy, FlowerColorId.White), new(FlowerFamilyId.Daisy, FlowerColorId.Yellow)
        ];

        var counts = FlowerHybridizationCalculator.Calculate(2, 2, plants, FlowerHybridizationRules.Recipes);

        Assert.That(counts.TotalJudgments, Is.Zero);
        Assert.That(counts.PerFlowerJudgments, Is.EqualTo(new[] { 0, 0, 0, 0 }));
    }

    [Test]
    public void OpenCrossCellsAllowTheTwoByTwoPatternToPlant()
    {
        FlowerPlant?[] plants = new FlowerPlant?[16];
        plants[5] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White);
        plants[6] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.Yellow);
        plants[9] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White);
        plants[10] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.Yellow);

        var counts = FlowerHybridizationCalculator.Calculate(4, 4, plants, FlowerHybridizationRules.Recipes);

        Assert.That(counts.TotalJudgments, Is.EqualTo(8));
    }

    [Test]
    public void OnlyListedPairsWithinTheSameFamilyAreCompatible()
    {
        FlowerPlant?[] plants = new FlowerPlant?[9];
        plants[0] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White);
        plants[1] = new FlowerPlant(FlowerFamilyId.Sunflower, FlowerColorId.Yellow);

        var counts = FlowerHybridizationCalculator.Calculate(3, 3, plants, FlowerHybridizationRules.Recipes);

        Assert.That(counts.TotalJudgments, Is.Zero);
    }

    [Test]
    public void AdjacentCellsIncludeDiagonalsButDoNotWrapAcrossBoardEdges()
    {
        FlowerPlant?[] plants = new FlowerPlant?[9];
        plants[0] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White);
        plants[4] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.Yellow);
        plants[8] = new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White);

        var counts = FlowerHybridizationCalculator.Calculate(3, 3, plants, FlowerHybridizationRules.Recipes);

        Assert.That(counts.TotalJudgments, Is.EqualTo(4));
        Assert.That(counts.PerFlowerJudgments, Is.EqualTo(new[] { 1, 0, 0, 0, 2, 0, 0, 0, 1 }));
    }

    [Test]
    public void RuleCatalogIncludesAllSuppliedRecipesAndExtendedEntries()
    {
        FlowerHybridRecipe[] expected =
        [
            new(FlowerFamilyId.Daisy, FlowerColorId.White, FlowerColorId.Yellow, FlowerColorId.Champagne),
            new(FlowerFamilyId.Daisy, FlowerColorId.Teal, FlowerColorId.Teal, FlowerColorId.Lime),
            new(FlowerFamilyId.Daisy, FlowerColorId.Champagne, FlowerColorId.Lime, FlowerColorId.DeepViolet),
            new(FlowerFamilyId.MoonRose, FlowerColorId.Pink, FlowerColorId.Blue, FlowerColorId.Mauve),
            new(FlowerFamilyId.MoonRose, FlowerColorId.Teal, FlowerColorId.Teal, FlowerColorId.Cream),
            new(FlowerFamilyId.MoonRose, FlowerColorId.Mauve, FlowerColorId.Mauve, FlowerColorId.BlackVelvet),
            new(FlowerFamilyId.Lily, FlowerColorId.Yellow, FlowerColorId.White, FlowerColorId.GoldenYellow),
            new(FlowerFamilyId.Lily, FlowerColorId.Teal, FlowerColorId.Teal, FlowerColorId.Mauve),
            new(FlowerFamilyId.Lily, FlowerColorId.Mauve, FlowerColorId.Mauve, FlowerColorId.BlackVelvet),
            new(FlowerFamilyId.Sunflower, FlowerColorId.Yellow, FlowerColorId.Red, FlowerColorId.Tangerine),
            new(FlowerFamilyId.Sunflower, FlowerColorId.Green, FlowerColorId.Green, FlowerColorId.Cream),
            new(FlowerFamilyId.Sunflower, FlowerColorId.Tangerine, FlowerColorId.Cream, FlowerColorId.PastelPink),
            new(FlowerFamilyId.KingProtea, FlowerColorId.Purple, FlowerColorId.White, FlowerColorId.Blush),
            new(FlowerFamilyId.KingProtea, FlowerColorId.Red, FlowerColorId.Red, FlowerColorId.Russet),
            new(FlowerFamilyId.KingProtea, FlowerColorId.Russet, FlowerColorId.Russet, FlowerColorId.Sunset),
            new(FlowerFamilyId.Amaryllis, FlowerColorId.Red, FlowerColorId.White, FlowerColorId.Blush),
            new(FlowerFamilyId.Amaryllis, FlowerColorId.Orange, FlowerColorId.Orange, FlowerColorId.Canary),
            new(FlowerFamilyId.Amaryllis, FlowerColorId.Canary, FlowerColorId.Canary, FlowerColorId.Lime),
            new(FlowerFamilyId.Dahlia, FlowerColorId.Yellow, FlowerColorId.Teal, FlowerColorId.Cream),
            new(FlowerFamilyId.Dahlia, FlowerColorId.Yellow, FlowerColorId.Orange, FlowerColorId.PastelPink),
            new(FlowerFamilyId.Dahlia, FlowerColorId.Cream, FlowerColorId.PastelPink, FlowerColorId.Blush),
            new(FlowerFamilyId.Dahlia, FlowerColorId.PastelPink, FlowerColorId.PastelPink, FlowerColorId.Amethyst),
            new(FlowerFamilyId.Bellflower, FlowerColorId.White, FlowerColorId.White, FlowerColorId.Coral),
            new(FlowerFamilyId.Bellflower, FlowerColorId.Yellow, FlowerColorId.Teal, FlowerColorId.SkyBlue),
            new(FlowerFamilyId.Bellflower, FlowerColorId.Yellow, FlowerColorId.Coral, FlowerColorId.RosePink),
            new(FlowerFamilyId.Bellflower, FlowerColorId.RosePink, FlowerColorId.SkyBlue, FlowerColorId.Starlace),
            new(FlowerFamilyId.Violet, FlowerColorId.Purple, FlowerColorId.Pink, FlowerColorId.Fuchsia),
            new(FlowerFamilyId.Violet, FlowerColorId.Pink, FlowerColorId.Teal, FlowerColorId.Primrose),
            new(FlowerFamilyId.Violet, FlowerColorId.Purple, FlowerColorId.Fuchsia, FlowerColorId.Twilight),
            new(FlowerFamilyId.Violet, FlowerColorId.Twilight, FlowerColorId.Twilight, FlowerColorId.BlackVelvet),
            new(FlowerFamilyId.Violet, FlowerColorId.Primrose, FlowerColorId.Twilight, FlowerColorId.NightStar),
            new(FlowerFamilyId.Canna, FlowerColorId.Red, FlowerColorId.Orange, FlowerColorId.Blush),
            new(FlowerFamilyId.Canna, FlowerColorId.Yellow, FlowerColorId.Yellow, FlowerColorId.Saffron),
            new(FlowerFamilyId.Canna, FlowerColorId.Saffron, FlowerColorId.Saffron, FlowerColorId.JadeGold),
            new(FlowerFamilyId.Canna, FlowerColorId.Blush, FlowerColorId.JadeGold, FlowerColorId.Champagne),
            new(FlowerFamilyId.Portulaca, FlowerColorId.Purple, FlowerColorId.White, FlowerColorId.Fuchsia),
            new(FlowerFamilyId.Portulaca, FlowerColorId.Purple, FlowerColorId.Yellow, FlowerColorId.Tangerine),
            new(FlowerFamilyId.Portulaca, FlowerColorId.White, FlowerColorId.Fuchsia, FlowerColorId.Blush),
            new(FlowerFamilyId.Portulaca, FlowerColorId.Yellow, FlowerColorId.Blush, FlowerColorId.Sunset),
            new(FlowerFamilyId.Portulaca, FlowerColorId.Blush, FlowerColorId.Blush, FlowerColorId.PinkSunset),
            new(FlowerFamilyId.Agapanthus, FlowerColorId.Blue, FlowerColorId.White, FlowerColorId.BlueAndWhite),
            new(FlowerFamilyId.Agapanthus, FlowerColorId.Purple, FlowerColorId.White, FlowerColorId.Blush),
            new(FlowerFamilyId.Agapanthus, FlowerColorId.White, FlowerColorId.BlueAndWhite, FlowerColorId.BabyBlue),
            new(FlowerFamilyId.Agapanthus, FlowerColorId.Purple, FlowerColorId.Blush, FlowerColorId.BlackVelvet),
            new(FlowerFamilyId.WinterAdonis, FlowerColorId.Orange, FlowerColorId.White, FlowerColorId.Cream),
            new(FlowerFamilyId.WinterAdonis, FlowerColorId.Red, FlowerColorId.White, FlowerColorId.Blush),
            new(FlowerFamilyId.WinterAdonis, FlowerColorId.White, FlowerColorId.Cream, FlowerColorId.SkyBlue),
            new(FlowerFamilyId.WinterAdonis, FlowerColorId.White, FlowerColorId.SkyBlue, FlowerColorId.Frostwhite)
        ];

        Assert.That(FlowerHybridizationRules.Recipes, Has.Count.EqualTo(48));
        Assert.That(FlowerHybridizationRules.Recipes, Is.EquivalentTo(expected));
    }
}

[TestFixture]
public sealed class FlowerHybridizationBoardViewModelTests
{
    [Test]
    [Category("Unit")]
    public void LocalIconNamesIncludeTheFlowerFamilyToDisambiguatePurple()
    {
        Assert.That(FlowerIconCatalog.GetFileName(FlowerFamilyId.Violet, FlowerColorId.Purple),
            Is.EqualTo("violet.webp"));
        Assert.That(FlowerIconCatalog.GetFileName(FlowerFamilyId.Agapanthus, FlowerColorId.Purple),
            Is.EqualTo("purple-agapanthus.webp"));
        Assert.That(FlowerIconCatalog.GetFileName(FlowerFamilyId.Amaryllis, FlowerColorId.Lime),
            Is.EqualTo("lime-amaryllis.webp"));
        Assert.That(FlowerHybridizationRules.Recipes
            .SelectMany(recipe => new[]
            {
                (recipe.Family, recipe.ParentA),
                (recipe.Family, recipe.ParentB),
                (recipe.Family, recipe.Result)
            })
            .Distinct()
            .All(item => FlowerIconCatalog.GetFileName(item.Family, item.Item2) is not null),
            Is.True);
    }

    [Test]
    [Category("Unit")]
    public void CatalogKeepsChineseLabelsSeparateFromStableIdsAndGroupsByChineseCategory()
    {
        Assert.That(FlowerCatalog.Families.Select(family => family.Name),
            Is.EqualTo(new[]
            {
                "雏菊", "月季", "百合", "向日葵", "帝王花", "朱顶红", "小丽花",
                "风铃草", "百子莲", "冰凌花", "美人蕉", "马齿苋", "紫罗兰"
            }));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Amaryllis, FlowerColorId.Lime),
            Is.EqualTo("青夏"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Bellflower, FlowerColorId.Coral),
            Is.EqualTo("浅粉"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Dahlia, FlowerColorId.Amethyst),
            Is.EqualTo("嫣紫"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Canna, FlowerColorId.Saffron),
            Is.EqualTo("炽金"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Violet, FlowerColorId.NightStar),
            Is.EqualTo("星什"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.WinterAdonis, FlowerColorId.Frostwhite),
            Is.EqualTo("寒霜"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Canna, FlowerColorId.JadeGold),
            Is.EqualTo("玉金"));
        Assert.That(FlowerCatalog.GetColorName(FlowerFamilyId.Portulaca, FlowerColorId.PinkSunset),
            Is.EqualTo("霞粉"));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public async Task IconDecoderCreatesAndCachesFrozenThumbnails()
    {
        var path = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"flower-icon-{Guid.NewGuid():N}.png");
        var source = BitmapSource.Create(
            128, 64, 96, 96, PixelFormats.Bgra32, null, new byte[128 * 64 * 4], 128 * 4);
        source.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using (var stream = File.Create(path))
            encoder.Save(stream);

        try
        {
            var first = await FlowerIconCatalog.LoadImageAsync(path);
            var second = await FlowerIconCatalog.LoadImageAsync(path);

            Assert.That(first, Is.TypeOf<BitmapImage>());
            Assert.That(first!.IsFrozen, Is.True);
            Assert.That(((BitmapSource)first).PixelWidth, Is.EqualTo(64));
            Assert.That(((BitmapSource)first).PixelHeight, Is.EqualTo(32));
            Assert.That(second, Is.SameAs(first));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void ViewModelInitializesSwatchesForTheFullRecipeCatalog()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();

        Assert.That(viewModel.FlowerFamilies, Has.Count.EqualTo(13));
        Assert.That(viewModel.Cells, Has.Count.EqualTo(64));
        Assert.That(viewModel.FamilyCards
            .SelectMany(card => card.Diagram.Nodes)
            .Select(node => node.Color)
            .All(color => color.Image is null), Is.True);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void RecipeCardsUseChineseCategoriesAndTheBoardStartsCollapsed()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();

        Assert.That(viewModel.FamilyCards, Has.Count.EqualTo(13));
        Assert.That(viewModel.CategoryGroups.Select(category => category.Name),
            Is.EqualTo(new[] { "常驻花卉", "星海花种", "赛季限定" }));
        var categoriesByName = viewModel.CategoryGroups.ToDictionary(category => category.Name);
        Assert.That(categoriesByName["常驻花卉"].Cards.Select(card => card.Family),
            Is.EqualTo(new[] { "雏菊", "月季", "百合", "向日葵", "帝王花", "朱顶红" }));
        Assert.That(categoriesByName["星海花种"].Cards.Select(card => card.Family),
            Is.EqualTo(new[] { "小丽花", "风铃草", "百子莲", "美人蕉", "马齿苋", "紫罗兰" }));
        Assert.That(categoriesByName["赛季限定"].Cards.Select(card => card.Family),
            Is.EqualTo(new[] { "冰凌花" }));
        Assert.That(viewModel.BoardExpanded, Is.False);
        Assert.That(viewModel.RecipeOverviewVisibility, Is.EqualTo(System.Windows.Visibility.Visible));
        Assert.That(viewModel.BoardVisibility, Is.EqualTo(System.Windows.Visibility.Collapsed));
        Assert.That(viewModel.SelectedColor, Is.Null);
        Assert.That(viewModel.FamilyCards.SelectMany(card => card.Diagram.Nodes)
            .Any(node => node.Color.IsSelected), Is.False);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void ChangingFlowerFamilyClearsSelectionWithoutSelectingAColor()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var whiteDaisy = viewModel.FamilyCards
            .Single(card => card.Family == "雏菊")
            .Diagram.Nodes.Single(node => node.Depth == 0 && node.Color.Name == "白").Color;
        viewModel.SelectFlower(whiteDaisy);

        viewModel.SelectedFamily = "月季";

        Assert.That(viewModel.BoardExpanded, Is.True);
        Assert.That(viewModel.SelectedFamily, Is.EqualTo("月季"));
        Assert.That(viewModel.SelectedColor, Is.Null);
        Assert.That(whiteDaisy.IsSelected, Is.False);
        Assert.That(viewModel.FamilyCards.SelectMany(card => card.Diagram.Nodes)
            .Any(node => node.Color.IsSelected), Is.False);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void CollapsingBoardClearsSelectionAndRetainsPlantedFlowers()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var whiteDaisy = viewModel.FamilyCards
            .Single(card => card.Family == "雏菊")
            .Diagram.Nodes.Single(node => node.Depth == 0 && node.Color.Name == "白").Color;
        viewModel.SelectFlower(whiteDaisy);
        viewModel.ToggleCell(viewModel.Cells[0]);

        viewModel.BoardExpanded = false;

        Assert.That(viewModel.SelectedColor, Is.Null);
        Assert.That(whiteDaisy.IsSelected, Is.False);
        Assert.That(viewModel.FamilyCards.SelectMany(card => card.Diagram.Nodes)
            .Any(node => node.Color.IsSelected), Is.False);
        Assert.That(viewModel.Cells[0].Plant,
            Is.EqualTo(new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White)));

        viewModel.BoardExpanded = true;

        Assert.That(viewModel.SelectedColor, Is.Null);
        Assert.That(viewModel.FamilyCards.SelectMany(card => card.Diagram.Nodes)
            .Any(node => node.Color.IsSelected), Is.False);
        Assert.That(viewModel.Cells[0].Plant,
            Is.EqualTo(new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White)));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void DaisyRecipeTreeShowsBaseFormulasBeforeTheFinalHybridAndSelectsAPlant()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var card = viewModel.FamilyCards.Single(item => item.Family == "雏菊");
        var diagram = card.Diagram;

        Assert.That(diagram.Nodes.Where(node => node.Depth == 0).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "白", "黄", "青", "青" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 1).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "香槟", "青夏" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 2).Select(node => node.Color.Name),
            Is.EqualTo(new[] { "堇紫" }));
        Assert.That(diagram.Connectors, Has.Count.EqualTo(3));

        var champagne = diagram.Connectors.Single(connector => connector.Result.Color.Name == "香槟").Result;
        var summerGreen = diagram.Connectors.Single(connector => connector.Result.Color.Name == "青夏").Result;
        var finalConnector = diagram.Connectors.Single(connector => connector.Result.Color.Name == "堇紫");
        Assert.That(finalConnector.ParentA, Is.SameAs(champagne));
        Assert.That(finalConnector.ParentB, Is.SameAs(summerGreen));
        Assert.That(diagram.Width, Is.EqualTo(192));
        Assert.That(card.CardWidth, Is.EqualTo(210));

        var whiteDaisy = diagram.Nodes.Single(node => node.Depth == 0 && node.Color.Name == "白").Color;
        viewModel.SelectFlower(whiteDaisy);
        viewModel.ToggleCell(viewModel.Cells[0]);

        Assert.That(viewModel.BoardExpanded, Is.True);
        Assert.That(viewModel.SelectedColor, Is.SameAs(whiteDaisy));
        Assert.That(viewModel.Cells[0].Plant,
            Is.EqualTo(new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White)));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void MooncycleRosePlacesIndependentRecipesSideBySideAndFinalHybridBelow()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var card = viewModel.FamilyCards.Single(item => item.Family == "月季");
        var diagram = card.Diagram;

        Assert.That(diagram.Nodes.Where(node => node.Depth == 0).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "粉", "蓝", "青", "青" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 1).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "紫霞", "紫霞", "奶黄" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 2).Select(node => node.Color.Name),
            Is.EqualTo(new[] { "黑绒" }));

        var purpleRecipe = diagram.Connectors.Single(connector => connector.Result.Color.Name == "紫霞");
        var custardRecipe = diagram.Connectors.Single(connector => connector.Result.Color.Name == "奶黄");
        var blackVelvetRecipe = diagram.Connectors.Single(connector => connector.Result.Color.Name == "黑绒");
        Assert.That(purpleRecipe.Result.Depth, Is.EqualTo(custardRecipe.Result.Depth));
        Assert.That(purpleRecipe.Result.CenterX, Is.Not.EqualTo(custardRecipe.Result.CenterX));
        Assert.That(blackVelvetRecipe.ParentA, Is.SameAs(purpleRecipe.Result));
        Assert.That(blackVelvetRecipe.ParentB, Is.Not.SameAs(blackVelvetRecipe.ParentA));
        Assert.That(blackVelvetRecipe.ParentB.IsDisplayCopy, Is.True);
        Assert.That(blackVelvetRecipe.ParentB.Color, Is.SameAs(purpleRecipe.Result.Color));
        Assert.That(Math.Abs(purpleRecipe.ParentA.CenterX - purpleRecipe.ParentB.CenterX),
            Is.EqualTo(FlowerRecipeDiagramLayout.NodeWidth));
        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "紫霞" && !node.IsDisplayCopy),
            Is.EqualTo(1));
        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "紫霞" && node.IsDisplayCopy),
            Is.EqualTo(1));
        Assert.That(card.CardWidth, Is.LessThan(330));
        Assert.That(viewModel.FamilyCards.Select(item => item.CardWidth).Distinct().Count(),
            Is.GreaterThan(1));

        foreach (var familyCard in viewModel.FamilyCards)
        {
            Assert.That(familyCard.Diagram.Nodes.All(node =>
                node.Left >= 0
                    && node.Left + FlowerRecipeDiagramLayout.NodeWidth <= familyCard.Diagram.Width),
                Is.True, $"{familyCard.Family} contains a node outside its diagram bounds.");

            foreach (var layer in familyCard.Diagram.Nodes.GroupBy(node => node.Depth))
            {
                var centers = layer.Select(node => node.CenterX).Order().ToArray();
                var gaps = centers.Skip(1).Zip(centers, (next, previous) => next - previous);
                Assert.That(gaps.All(gap => gap >= FlowerRecipeDiagramLayout.NodeWidth),
                    Is.True, $"{familyCard.Family} depth {layer.Key} contains overlapping nodes.");
            }
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void RepeatedIntermediateHybridParentsReuseOneResultNode()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var diagram = viewModel.FamilyCards
            .Single(card => card.Family == "月季")
            .Diagram;
        var finalStep = diagram.Connectors.Single(connector => connector.Result.Color.Name == "黑绒");

        Assert.That(finalStep.ParentA.Color.Name, Is.EqualTo("紫霞"));
        Assert.That(finalStep.ParentB.Color.Name, Is.EqualTo("紫霞"));
        Assert.That(finalStep.ParentA, Is.Not.SameAs(finalStep.ParentB));
        Assert.That(finalStep.ParentA.IsDisplayCopy, Is.False);
        Assert.That(finalStep.ParentB.IsDisplayCopy, Is.True);
        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "紫霞" && !node.IsDisplayCopy),
            Is.EqualTo(1));
        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "紫霞" && node.IsDisplayCopy),
            Is.EqualTo(1));
    }

    [TestCase("月季", "紫霞", "黑绒")]
    [TestCase("百合", "紫霞", "黑绒")]
    [TestCase("帝王花", "瑰茶", "炽霞")]
    [TestCase("朱顶红", "雀黄", "青夏")]
    [TestCase("小丽花", "淡粉", "嫣紫")]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void HybridSelfCrossRendersTwoDistinctAdjacentParents(
        string family,
        string parentName,
        string resultName)
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var diagram = viewModel.FamilyCards.Single(card => card.Family == family).Diagram;
        var connector = diagram.Connectors.Single(item => item.Result.Color.Name == resultName);

        Assert.That(connector.ParentA.Color.Name, Is.EqualTo(parentName));
        Assert.That(connector.ParentB.Color.Name, Is.EqualTo(parentName));
        Assert.That(connector.ParentA, Is.Not.SameAs(connector.ParentB));
        Assert.That(connector.ParentA.Depth, Is.EqualTo(connector.ParentB.Depth));
        Assert.That(Math.Abs(connector.ParentA.CenterX - connector.ParentB.CenterX),
            Is.EqualTo(FlowerRecipeDiagramLayout.NodeWidth));
        Assert.That(diagram.Nodes.Count(node =>
            node.Color.Name == parentName && !node.IsDisplayCopy), Is.EqualTo(1));
        Assert.That(diagram.Nodes.Count(node =>
            node.Color.Name == parentName && node.IsDisplayCopy), Is.EqualTo(1));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void KingProteaShowsRoseTeaOnceAndKeepsItsTwoBaseParents()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var diagram = viewModel.FamilyCards
            .Single(card => card.Family == "帝王花")
            .Diagram;
        var roseTeaStep = diagram.Connectors.Single(connector => connector.Result.Color.Name == "瑰茶");
        var finalStep = diagram.Connectors.Single(connector => connector.Result.Color.Name == "炽霞");

        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "瑰茶" && !node.IsDisplayCopy),
            Is.EqualTo(1));
        Assert.That(diagram.Nodes.Count(node => node.Color.Name == "瑰茶" && node.IsDisplayCopy),
            Is.EqualTo(1));
        Assert.That(roseTeaStep.ParentA.Color.Name, Is.EqualTo("红"));
        Assert.That(roseTeaStep.ParentB.Color.Name, Is.EqualTo("红"));
        Assert.That(roseTeaStep.ParentA, Is.Not.SameAs(roseTeaStep.ParentB));
        Assert.That(finalStep.ParentA, Is.SameAs(roseTeaStep.Result));
        Assert.That(finalStep.ParentB, Is.Not.SameAs(finalStep.ParentA));
        Assert.That(finalStep.ParentB.IsDisplayCopy, Is.True);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void BranchingTreeReusesIntermediateResultNodesAndKeepsLeavesOnTop()
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var diagram = viewModel.FamilyCards
            .Single(card => card.Family == "风铃草")
            .Diagram;

        Assert.That(diagram.Nodes.Where(node => node.Depth == 0).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "白", "白", "黄", "青" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 1).Select(node => node.Color.Name),
            Is.EquivalentTo(new[] { "浅粉", "黄", "淡蓝" }));
        Assert.That(diagram.Nodes.Where(node => node.Depth == 2).Select(node => node.Color.Name),
            Is.EqualTo(new[] { "绯粉" }));

        var coral = diagram.Connectors.Single(connector => connector.Result.Color.Name == "浅粉").Result;
        var rosePink = diagram.Connectors.Single(connector => connector.Result.Color.Name == "绯粉").Result;
        var skyBlue = diagram.Connectors.Single(connector => connector.Result.Color.Name == "淡蓝").Result;
        var finalConnector = diagram.Connectors.Single(connector => connector.Result.Color.Name == "星漫");

        Assert.That(finalConnector.ParentA, Is.SameAs(rosePink));
        Assert.That(finalConnector.ParentB, Is.SameAs(skyBlue));
        Assert.That(rosePink.Depth, Is.GreaterThan(coral.Depth));
        var yellowParent = diagram.Connectors
            .Single(connector => connector.Result.Color.Name == "绯粉")
            .ParentA;
        Assert.That(yellowParent.Color.Name, Is.EqualTo("黄"));
        Assert.That(yellowParent.Depth, Is.EqualTo(coral.Depth));
        Assert.That(Math.Abs(yellowParent.CenterX - coral.CenterX),
            Is.EqualTo(FlowerRecipeDiagramLayout.NodeWidth));
        Assert.That(diagram.Width, Is.EqualTo(192));
        Assert.That(diagram.Height, Is.EqualTo(244));
    }

    [TestCase("风铃草", "黄", "浅粉", "绯粉")]
    [TestCase("紫罗兰", "紫", "嫣红", "嫣夜")]
    [TestCase("马齿苋", "白", "嫣红", "奶桃")]
    [TestCase("百子莲", "白", "蓝白", "摇篮")]
    [TestCase("百子莲", "紫", "奶桃", "黑绒")]
    [TestCase("冰凌花", "白", "奶黄", "浅蓝")]
    [Apartment(ApartmentState.STA)]
    [Category("Unit")]
    public void BaseParentInMixedHybridRecipeMovesBesideHybridParent(
        string family,
        string baseName,
        string hybridName,
        string resultName)
    {
        var viewModel = new FlowerHybridizationBoardViewModel();
        var diagram = viewModel.FamilyCards.Single(card => card.Family == family).Diagram;
        var connector = diagram.Connectors.Single(item => item.Result.Color.Name == resultName);
        var parents = new[] { connector.ParentA, connector.ParentB };
        var baseParent = parents.Single(parent => parent.Color.Name == baseName);
        var hybridParent = parents.Single(parent => parent.Color.Name == hybridName);

        Assert.That(baseParent.Depth, Is.EqualTo(hybridParent.Depth));
        Assert.That(baseParent.Depth, Is.GreaterThan(0));
        Assert.That(Math.Abs(baseParent.CenterX - hybridParent.CenterX),
            Is.EqualTo(FlowerRecipeDiagramLayout.NodeWidth));
        Assert.That(diagram.Nodes.Any(node => node.Color.Name == baseName && node.Depth == 0),
            Is.True, $"{family} should keep its other base-flower use at the top layer.");
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [Category("Unit")]
    public void NavigationLazilyLoadsAndReusesTheFlowerPage()
    {
        var app = new App();
        app.InitializeComponent();
        var viewModel = new WorkbenchViewModel(new PreviewSession());
        var window = new MainWindow { DataContext = viewModel, Width = 1060, Height = 665 };
        app.MainWindow = window;
        window.Show();

        try
        {
            Assert.That(FindVisual<FlowerHybridizationBoard>(window), Is.Null);

            viewModel.Navigate.Execute("FlowerHybridization");
            window.UpdateLayout();
            var board = FindVisual<FlowerHybridizationBoard>(window);

            Assert.That(board, Is.Not.Null);
            Assert.That(board!.ViewModel.CategoryGroups, Has.Count.EqualTo(3));
            Assert.That(board.ViewModel.BoardExpanded, Is.False);
            Assert.That(board.ViewModel.RecipeOverviewVisibility, Is.EqualTo(Visibility.Visible));
            Assert.That(board.ViewModel.BoardVisibility, Is.EqualTo(Visibility.Collapsed));
            var recipeOverview = FindVisualMatching<ItemsControl>(board,
                control => AutomationProperties.GetAutomationId(control) == "FlowerRecipeCategories")
                ?? throw new InvalidOperationException("The flower recipe overview was not rendered.");
            Assert.That(recipeOverview.IsVisible, Is.True);

            var firstNode = board.ViewModel.FamilyCards
                .Single(card => card.Family == "雏菊")
                .Diagram.Nodes.First(node => node.Depth == 0).Color;
            board.ViewModel.SelectFlower(firstNode);
            window.UpdateLayout();

            Assert.That(board.ViewModel.BoardExpanded, Is.True);
            Assert.That(board.ViewModel.BoardVisibility, Is.EqualTo(Visibility.Visible));
            Assert.That(recipeOverview.IsVisible, Is.False);
            Assert.That(board.ViewModel.SelectedColor, Is.SameAs(firstNode));
            var simulationButton = FindVisualMatching<Button>(board,
                button => AutomationProperties.GetName(button) == "杂交模拟计算")
                ?? throw new InvalidOperationException("The simulation button was not rendered.");
            var layout = FindVisualMatching<Grid>(board,
                grid => AutomationProperties.GetAutomationId(grid) == "FlowerHybridizationResponsiveLayout")
                ?? throw new InvalidOperationException("The responsive flower layout was not rendered.");
            var familyPanel = FindVisualMatching<Grid>(board,
                panel => AutomationProperties.GetAutomationId(panel) == "FlowerFamilyPanel")
                ?? throw new InvalidOperationException("The flower family panel was not rendered.");
            var boardPanel = FindVisualMatching<Grid>(board,
                grid => AutomationProperties.GetAutomationId(grid) == "FlowerSimulationPanel")
                ?? throw new InvalidOperationException("The simulation board panel was not rendered.");
            var boardViewport = FindVisualMatching<Grid>(board,
                grid => AutomationProperties.GetAutomationId(grid) == "FlowerHybridizationBoardViewport")
                ?? throw new InvalidOperationException("The board viewport was not rendered.");
            var cells = FindVisualMatching<ItemsControl>(board,
                control => AutomationProperties.GetAutomationId(control) == "FlowerHybridizationBoard")
                ?? throw new InvalidOperationException("The hybridization board was not rendered.");
            var pageScroll = FindVisualMatching<ScrollViewer>(window, scrollViewer => scrollViewer.Name == "PageScroll")
                ?? throw new InvalidOperationException("The page viewport was not rendered.");
            var cellButtons = FindVisuals<Button>(cells)
                .Where(button => button.DataContext is FlowerBoardCell)
                .ToArray();

            Assert.That(simulationButton.Content, Is.EqualTo("杂交模拟计算"));
            window.UpdateLayout();
            Assert.That(layout.ActualWidth, Is.GreaterThan(0));
            Assert.That(Grid.GetColumn(familyPanel), Is.Zero);
            Assert.That(Grid.GetColumn(boardPanel), Is.EqualTo(1));
            var familyPicker = FindVisualMatching<ComboBox>(familyPanel,
                picker => AutomationProperties.GetAutomationId(picker) == "FlowerFamilyPicker");
            var familyCardViewport = FindVisualMatching<ScrollViewer>(familyPanel,
                viewport => AutomationProperties.GetAutomationId(viewport) == "FlowerSelectedFamilyCardViewport");
            var selectedCard = FindVisualMatching<ContentControl>(familyPanel,
                content => AutomationProperties.GetAutomationId(content) == "FlowerSelectedFamilyCard");
            Assert.That(familyPicker, Is.Not.Null);
            Assert.That(familyPicker!.IsVisible, Is.True);
            Assert.That(familyCardViewport, Is.Not.Null);
            Assert.That(familyCardViewport!.IsVisible, Is.True);
            Assert.That(familyCardViewport.ActualWidth, Is.GreaterThan(0));
            Assert.That(familyCardViewport.ActualHeight, Is.GreaterThan(0));
            Assert.That(selectedCard, Is.Not.Null);
            Assert.That(selectedCard!.IsVisible, Is.True);
            Assert.That(selectedCard.Content, Is.SameAs(board.ViewModel.SelectedCard));
            Assert.That(pageScroll.VerticalScrollBarVisibility, Is.EqualTo(ScrollBarVisibility.Disabled));
            var familyCardViewportBounds = familyCardViewport.TransformToAncestor(layout)
                .TransformBounds(new Rect(familyCardViewport.RenderSize));
            var boardPanelBounds = boardPanel.TransformToAncestor(layout)
                .TransformBounds(new Rect(boardPanel.RenderSize));
            Assert.That(familyCardViewportBounds.Right, Is.LessThanOrEqualTo(boardPanelBounds.Left + 1));
            Assert.That(boardViewport.ActualWidth, Is.GreaterThan(0));
            Assert.That(boardViewport.ActualHeight, Is.GreaterThan(0));
            Assert.That(cells.ActualWidth, Is.GreaterThan(0));
            Assert.That(Math.Abs(cells.ActualWidth - cells.ActualHeight), Is.LessThanOrEqualTo(1));
            Assert.That(cellButtons, Has.Length.EqualTo(64));
            Assert.That(cellButtons.All(button => button.Margin == new Thickness(0)), Is.True);
            Assert.That(cellButtons.All(button => button.BorderThickness == new Thickness(0)), Is.True);
            Assert.That(cellButtons.All(button =>
                button.HorizontalContentAlignment == HorizontalAlignment.Stretch
                    && button.VerticalContentAlignment == VerticalAlignment.Stretch), Is.True);
            var firstCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));
            var nextCellBounds = cellButtons[1].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[1].RenderSize));
            var nextRowCellBounds = cellButtons[8].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[8].RenderSize));
            Assert.That(Math.Abs(nextCellBounds.Left - firstCellBounds.Right), Is.LessThanOrEqualTo(1));
            Assert.That(Math.Abs(nextRowCellBounds.Top - firstCellBounds.Bottom), Is.LessThanOrEqualTo(1));
            var firstCellSurface = FindVisualMatching<Border>(cellButtons[0],
                border => border.BorderThickness == new Thickness(0.5)
                    && Equals(border.Background, board.ViewModel.Cells[0].FlowerBrush))
                ?? throw new InvalidOperationException("The cell color surface was not rendered.");
            var cellSurfaceBounds = firstCellSurface.TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(firstCellSurface.RenderSize));
            Assert.That(Math.Abs(cellSurfaceBounds.Left - firstCellBounds.Left), Is.LessThanOrEqualTo(1));
            Assert.That(Math.Abs(cellSurfaceBounds.Top - firstCellBounds.Top), Is.LessThanOrEqualTo(1));
            Assert.That(Math.Abs(cellSurfaceBounds.Width - firstCellBounds.Width), Is.LessThanOrEqualTo(1));
            Assert.That(Math.Abs(cellSurfaceBounds.Height - firstCellBounds.Height), Is.LessThanOrEqualTo(1));

            var totalJudgments = FindVisualMatching<TextBlock>(board,
                text => AutomationProperties.GetAutomationId(text) == "FlowerHybridizationTotalJudgments")
                ?? throw new InvalidOperationException("The total judgments statistic was not rendered.");
            var statisticsBounds = totalJudgments.TransformToAncestor(boardPanel)
                .TransformBounds(new Rect(totalJudgments.RenderSize));
            var boardBounds = cells.TransformToAncestor(boardPanel)
                .TransformBounds(new Rect(cells.RenderSize));
            Assert.That(statisticsBounds.Bottom, Is.LessThanOrEqualTo(boardBounds.Top));
            var occupiedCount = FindVisualMatching<TextBlock>(board,
                text => AutomationProperties.GetAutomationId(text) == "FlowerHybridizationOccupiedCount")
                ?? throw new InvalidOperationException("The occupied count statistic was not rendered.");
            var occupiedCountBounds = occupiedCount.TransformToAncestor(boardPanel)
                .TransformBounds(new Rect(occupiedCount.RenderSize));
            Assert.That(occupiedCountBounds.Bottom, Is.LessThanOrEqualTo(boardBounds.Top));

            var selectedNodeButton = FindVisualMatching<Button>(selectedCard,
                button => ReferenceEquals(button.DataContext, firstNode))
                ?? throw new InvalidOperationException("The selected flower node was not rendered in its card.");
            var selectedRing = FindVisualMatching<Border>(selectedNodeButton,
                border => border.CornerRadius == new CornerRadius(17))
                ?? throw new InvalidOperationException("The selected flower highlight was not rendered.");
            var selectedName = FindVisualMatching<TextBlock>(selectedNodeButton,
                text => text.Text == firstNode.Name)
                ?? throw new InvalidOperationException("The selected flower name was not rendered.");
            Assert.That(selectedRing.BorderThickness, Is.EqualTo(new Thickness(3)));
            Assert.That(selectedRing.BorderBrush, Is.EqualTo(board.FindResource("Accent")));
            Assert.That(selectedName.FontWeight, Is.EqualTo(FontWeights.SemiBold));

            var otherColor = board.ViewModel.SelectedCard.Diagram.Nodes
                .Select(node => node.Color)
                .First(color => !ReferenceEquals(color, firstNode));
            var otherNodeButton = FindVisualMatching<Button>(selectedCard,
                button => ReferenceEquals(button.DataContext, otherColor))
                ?? throw new InvalidOperationException("An unselected flower node was not rendered in its card.");
            var otherRing = FindVisualMatching<Border>(otherNodeButton,
                border => border.CornerRadius == new CornerRadius(17))
                ?? throw new InvalidOperationException("The unselected flower node was not rendered.");
            board.ViewModel.SelectFlower(otherColor);
            window.UpdateLayout();
            Assert.That(selectedRing.BorderThickness, Is.EqualTo(new Thickness(1)));
            Assert.That(otherRing.BorderThickness, Is.EqualTo(new Thickness(3)));
            board.ViewModel.SelectFlower(firstNode);
            window.UpdateLayout();

            var firstCell = board.ViewModel.Cells[0];
            board.ViewModel.ToggleCell(firstCell);
            firstCell.JudgmentCount = 1;
            window.UpdateLayout();

            Assert.That(window.IsVisible, Is.True);
            Assert.That(Application.Current!.Windows.Count, Is.EqualTo(1));
            Assert.That(firstCell.Plant,
                Is.EqualTo(new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White)));

            var countText = FindVisualMatching<TextBlock>(cellButtons[0], text => text.FontSize == 13)
                ?? throw new InvalidOperationException("The cell judgment label was not rendered.");
            Assert.That(countText.Visibility, Is.EqualTo(Visibility.Visible));
            var normalCountTextBounds = countText.TransformToAncestor(window)
                .TransformBounds(new Rect(countText.RenderSize));
            var normalBoardWidth = cells.ActualWidth;
            var normalCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));

            window.Width = 1360;
            window.Height = 820;
            window.UpdateLayout();

            var expandedCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));
            Assert.That(layout.ActualWidth, Is.GreaterThan(792));
            Assert.That(cells.ActualWidth, Is.GreaterThan(normalBoardWidth));
            Assert.That(expandedCellBounds.Width, Is.GreaterThan(normalCellBounds.Width));
            Assert.That(Math.Abs(cells.ActualWidth - cells.ActualHeight), Is.LessThanOrEqualTo(1));
            Assert.That(cells.ActualWidth, Is.LessThanOrEqualTo(boardViewport.ActualWidth + 1));
            Assert.That(cells.ActualHeight, Is.LessThanOrEqualTo(boardViewport.ActualHeight + 1));
            AssertBoardWithinPageViewport(cells, pageScroll);
            var expandedCountTextBounds = countText.TransformToAncestor(window)
                .TransformBounds(new Rect(countText.RenderSize));
            Assert.That(Math.Abs(expandedCountTextBounds.Height - normalCountTextBounds.Height),
                Is.LessThanOrEqualTo(0.1));
            Assert.That(familyPicker.IsVisible, Is.True);
            Assert.That(familyCardViewport.IsVisible, Is.True);
            Assert.That(selectedCard.IsVisible, Is.True);

            var wideCellWidth = expandedCellBounds.Width;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var shortCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));
            Assert.That(shortCellBounds.Width, Is.LessThan(wideCellWidth));
            Assert.That(Math.Abs(cells.ActualWidth - cells.ActualHeight), Is.LessThanOrEqualTo(1));
            Assert.That(cells.ActualHeight, Is.LessThanOrEqualTo(boardViewport.ActualHeight + 1));
            AssertBoardWithinPageViewport(cells, pageScroll);
            var shortCountTextBounds = countText.TransformToAncestor(window)
                .TransformBounds(new Rect(countText.RenderSize));
            Assert.That(Math.Abs(shortCountTextBounds.Height - normalCountTextBounds.Height),
                Is.LessThanOrEqualTo(0.1));

            window.Height = 820;
            window.Width = window.MinWidth;
            window.UpdateLayout();
            var narrowTallCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));
            Assert.That(narrowTallCellBounds.Width, Is.LessThan(wideCellWidth));
            AssertBoardWithinPageViewport(cells, pageScroll);

            window.Height = window.MinHeight;
            window.UpdateLayout();
            Assert.That(Grid.GetColumn(familyPanel), Is.Zero);
            Assert.That(Grid.GetColumn(boardPanel), Is.EqualTo(1));
            Assert.That(familyPicker.IsVisible, Is.True);
            Assert.That(familyCardViewport.IsVisible, Is.True);
            Assert.That(selectedCard.IsVisible, Is.True);
            Assert.That(cells.ActualWidth, Is.GreaterThan(0));
            var compactCellBounds = cellButtons[0].TransformToAncestor(boardViewport)
                .TransformBounds(new Rect(cellButtons[0].RenderSize));
            Assert.That(compactCellBounds.Width, Is.LessThan(wideCellWidth));
            Assert.That(Math.Abs(cells.ActualWidth - cells.ActualHeight), Is.LessThanOrEqualTo(1));
            Assert.That(cells.ActualWidth, Is.LessThanOrEqualTo(boardViewport.ActualWidth + 1));
            Assert.That(cells.ActualHeight, Is.LessThanOrEqualTo(boardViewport.ActualHeight + 1));
            AssertBoardWithinPageViewport(cells, pageScroll);
            var compactCountTextBounds = countText.TransformToAncestor(window)
                .TransformBounds(new Rect(countText.RenderSize));
            Assert.That(Math.Abs(compactCountTextBounds.Height - normalCountTextBounds.Height),
                Is.LessThanOrEqualTo(0.1));

            viewModel.Navigate.Execute("Run");
            window.UpdateLayout();
            Assert.That(board.IsVisible, Is.False);

            viewModel.Navigate.Execute("FlowerHybridization");
            window.UpdateLayout();
            Assert.That(FindVisual<FlowerHybridizationBoard>(window), Is.SameAs(board));
            Assert.That(board.IsVisible, Is.True);
            Assert.That(board.ViewModel.SelectedColor, Is.SameAs(firstNode));
            Assert.That(board.ViewModel.Cells[0].Plant,
                Is.EqualTo(new FlowerPlant(FlowerFamilyId.Daisy, FlowerColorId.White)));
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void AssertBoardWithinPageViewport(ItemsControl board, ScrollViewer pageScroll)
    {
        var boardBounds = board.TransformToAncestor(pageScroll)
            .TransformBounds(new Rect(board.RenderSize));
        Assert.That(boardBounds.Left, Is.GreaterThanOrEqualTo(-1));
        Assert.That(boardBounds.Top, Is.GreaterThanOrEqualTo(-1));
        Assert.That(boardBounds.Right, Is.LessThanOrEqualTo(pageScroll.ActualWidth + 1));
        Assert.That(boardBounds.Bottom, Is.LessThanOrEqualTo(pageScroll.ActualHeight + 1));
    }

    private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match)
            yield return match;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (var descendant in FindVisuals<T>(VisualTreeHelper.GetChild(root, index)))
                yield return descendant;
        }
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match)
            return match;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var result = FindVisual<T>(VisualTreeHelper.GetChild(root, index));
            if (result is not null)
                return result;
        }

        return null;
    }

    private static T? FindVisualMatching<T>(DependencyObject root, Func<T, bool> predicate)
        where T : DependencyObject
    {
        if (root is T match && predicate(match))
            return match;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var result = FindVisualMatching(VisualTreeHelper.GetChild(root, index), predicate);
            if (result is not null)
                return result;
        }

        return null;
    }
}
