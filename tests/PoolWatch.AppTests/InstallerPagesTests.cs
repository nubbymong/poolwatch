using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace PoolWatch.AppTests;

/// <summary>
/// The setup's own pages (installer/PoolWatch.iss): the words they show, the code that lays them out, and the images
/// they need. The Ready page's icons are unpacked when the wizard starts, and one that is missing is only logged (the
/// page shows without it), so these tests check that every icon the script can ask for is in installer/ready, at the
/// size its name says, for every display scale the script picks from. The pages' code first runs in CI's installer
/// test: its silent install still walks every page, and ci/installer-e2e.ps1 reads where each page's text ended from
/// the setup's log (<see cref="TheInstallerTestReadsTheLinesThePagesLog"/> holds its patterns to the script's lines).
/// </summary>
public sealed class InstallerPagesTests
{
    /// <summary>
    /// The height of Setup's font (9-point Segoe UI) at 100, 125, 150, 175 and 200% display scale. Setup scales by it,
    /// not by the display scale itself: ScaleX(N) is N times this height over 15, to the nearest pixel.
    /// </summary>
    private static readonly int[] FontHeights = [15, 20, 25, 30, 32];

    private static string RepoDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PoolWatch.slnx"))) return dir.FullName;
        throw new InvalidOperationException("PoolWatch.slnx not found above " + AppContext.BaseDirectory);
    }

    private static string Script() => File.ReadAllText(Path.Combine(RepoDir(), "installer", "PoolWatch.iss"));

    /// <summary>One section of the script, from its header to the next section's.</summary>
    private static string Section(string name)
    {
        string script = Script();
        var start = Regex.Match(script, $@"(?m)^\[{name}\]\r?$");
        Assert.True(start.Success, $"[{name}] is not in the script");
        var next = Regex.Match(script[(start.Index + start.Length)..], @"(?m)^\[[A-Za-z]+\]\r?$");
        return next.Success ? script.Substring(start.Index, start.Length + next.Index) : script[start.Index..];
    }

    private static string Entry(string section, string name) =>
        Regex.Match(Section(section), $@"(?m)^{name}=(.*?)\r?$").Groups[1].Value;

    /// <summary>
    /// The script's [Code] without its comments (<see cref="ScriptCode.Pascal"/>: each a bare <c>{}</c>), so a copy of a
    /// pinned line in a comment is not read as code.
    /// </summary>
    private static string Code() => ScriptCode.Pascal(UninstallerTests.CodeSection());

    /// <summary>
    /// One function or procedure of the script, from its header to its own last <c>end;</c>, read as <see cref="Code"/>
    /// reads the script, with every run of white space made one space: the only one of its name in the code, never a copy in
    /// a comment. Read only to count what is in it; a statement is pinned with <see cref="UninstallerTests.BlocksAround"/>
    /// or <see cref="UninstallerTests.Block"/>, which hold where it is.
    /// </summary>
    private static string Body(string name) => UninstallerTests.OneLine(ScriptCode.PascalRoutine(Code(), name));

    private static IReadOnlyList<string> BlocksAround(string routine, string statements) => UninstallerTests.BlocksAround(routine, statements);

    private static IReadOnlyList<string> Block(string routine, params string[] heads) => UninstallerTests.Block(routine, heads);

    /// <summary>A number constant of the script's code, set there once.</summary>
    private static int Number(string constant) => int.Parse(Assert.Single(Regex.Matches(Code(), $@"(?m)^\s*{constant} = (\d+);")).Groups[1].Value);

    [Fact]
    public void TheBetaWarningAppearsBeforeInstallOnBothPages()
    {
        string warning = Entry("CustomMessages", "BetaResetWarning");
        Assert.Contains("reinstalling this beta", warning);
        Assert.Contains("investigation progress and diagnostic logs", warning);
        Assert.Contains("each Windows account", warning);
        Assert.Contains("AI Dev Companion starts, even in the background, or when Storage Watch next opens", warning);
        Assert.Contains("Memory Watch settings and reports stay as they are", warning);
        foreach (string routine in new[] { "LayOutWelcomePage", "CreateReadyPage" })
            Assert.Contains("CustomMessage('BetaResetWarning')", Body(routine));
        Assert.Contains("AI Dev Companion starts, even in the background, or when Storage Watch next opens",
            Entry("CustomMessages", "BetaResetFinished"));
        Assert.Equal("AI-Dev-Companion-v{#AppVersion}-setup-win-x64", Entry("Setup", "OutputBaseFilename"));
    }

    /// <summary>A PNG's width and height, read from its header.</summary>
    private static (int Width, int Height) PngSize(string path)
    {
        byte[] head = new byte[24];
        using (var file = File.OpenRead(path)) file.ReadExactly(head);
        Assert.True(head.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }), path + " is not a PNG");
        return (BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20)));
    }

    [Fact]
    public void ThePagesSayWhatTheApprovedDesignSays()
    {
        Assert.Equal("no", Entry("Setup", "DisableWelcomePage"));
        Assert.Equal("yes", Entry("Setup", "DisableReadyMemo"));
        Assert.Equal("AI Dev Companion", Entry("Setup", "AppName"));
        Assert.Equal("AI Dev Companion", Entry("Setup", "UninstallDisplayName"));
        Assert.Equal("{{0FAA15F3-94EF-4192-B6DF-5CECFACD2E1C}", Entry("Setup", "AppId"));
        Assert.Equal("https://github.com/nubbymong/poolwatch", Entry("Setup", "AppPublisherURL"));
        Assert.Equal("https://github.com/nubbymong/poolwatch/issues", Entry("Setup", "AppSupportURL"));
        Assert.Equal(@"{autopf}\PoolWatch", Entry("Setup", "DefaultDirName"));
        Assert.Equal("admin", Entry("Setup", "PrivilegesRequired"));
        Assert.Equal("10.0.22000", Entry("Setup", "MinVersion"));
        Assert.Equal("Welcome to AI Dev Companion", Entry("Messages", "WelcomeLabel1"));
        Assert.Equal("Keep an eye on Windows memory, spot unusual growth and clear standby memory when you need to.", Entry("Messages", "WelcomeLabel2"));
        Assert.Equal("Setup installs AI Dev Companion {#AppVersion}. A short guide helps you choose what to monitor on this PC.", Entry("CustomMessages", "WelcomeSetup"));
        Assert.Equal("Click Next to continue.", Entry("Messages", "ClickNext"));
        Assert.Equal("Ready to install", Entry("Messages", "WizardReady"));
        Assert.Equal("AI Dev Companion is ready to install on this PC.", Entry("Messages", "ReadyLabel1"));
        Assert.Equal("Click Install to continue.", Entry("Messages", "ReadyLabel2a"));
        Assert.Equal("Click Install to continue.", Entry("Messages", "ReadyLabel2b"));
        Assert.Equal("Install", Entry("CustomMessages", "ReadyInstallTitle"));
        Assert.Equal("Into %1.", Entry("CustomMessages", "ReadyInstallText"));
        Assert.Equal("Start in the tray", Entry("CustomMessages", "ReadyTrayTitle"));
        Assert.Equal("Next to the clock, as administrator, so it can read the kernel pool.", Entry("CustomMessages", "ReadyTrayText"));
        Assert.Equal("Set up in about 3 minutes", Entry("CustomMessages", "ReadySetupTitle"));
        Assert.Equal("Choose what to monitor on this PC.", Entry("CustomMessages", "ReadySetupText"));
        Assert.Equal("You stay in control", Entry("CustomMessages", "ReadySafeTitle"));
        Assert.Equal("You choose which fixes to apply. Uninstalling restores recorded changes or explains what could not be restored.", Entry("CustomMessages", "ReadySafeText"));
        Assert.Equal("AI Dev Companion is installed", Entry("Messages", "FinishedHeadingLabel"));
        // LayOutFinishedPage always shows FinishedLabel, where Inno Setup picks one of the two: they must say the same.
        const string finished = "Open the setup guide to choose your settings. You can find AI Dev Companion next to the clock.";
        Assert.Equal(finished, Entry("Messages", "FinishedLabel"));
        Assert.Equal(finished, Entry("Messages", "FinishedLabelNoIcons"));
        // The tick box under it, ticked: a postinstall entry without "unchecked".
        Assert.Matches(@"(?m)^Filename: ""\{app\}\\PoolWatch\.exe""; Description: ""Start AI Dev Companion now""; Flags: postinstall (?!.*unchecked)", Section("Run"));
        // The first step names the folder Setup really installs into, and the Finished page drops "Click Finish to exit Setup.".
        Assert.Empty(BlocksAround("LayOutReadyPage", "StepTexts[0].Caption := FmtMessage(CustomMessage('ReadyInstallText'), [WizardDirValue]);"));
        // (Its words for a setup that finishes at the next restart are its own: FinishText.)
        Assert.Empty(BlocksAround("LayOutFinishedPage", "if FinishAtRestart then begin ... end else if ExistingInstall then begin ... end else WizardForm.FinishedLabel.Caption := SetupMessage(msgFinishedLabel) + #13#10;"));
    }

    [Fact]
    public void AnExistingInstallUsesTheUpgradeCopyUnlessTheUpdateNeedsARestart()
    {
        Assert.Equal("Update AI Dev Companion", Entry("CustomMessages", "UpgradeHeading"));
        Assert.Equal("AI Dev Companion is the new name for PoolWatch. Setup updates your existing installation in place.", Entry("CustomMessages", "UpgradeMission"));
        Assert.Equal("Your settings and reports stay on this PC. When you open AI Dev Companion, you can finish any setup choices you skipped.", Entry("CustomMessages", "UpgradeSetup"));
        Assert.Equal("Ready to update", Entry("CustomMessages", "UpgradeReadyHeading"));
        Assert.Equal("Setup is ready to update AI Dev Companion on this PC.", Entry("CustomMessages", "UpgradeReadySummary"));
        Assert.Equal("Keep your settings", Entry("CustomMessages", "UpgradeStep"));
        Assert.Equal("Review your choices in Settings at any time.", Entry("CustomMessages", "UpgradeDetails"));
        Assert.Equal("AI Dev Companion is updated", Entry("CustomMessages", "UpgradeFinished"));
        Assert.Equal("Your settings and reports are still in the same place. Open AI Dev Companion next to the clock to continue.", Entry("CustomMessages", "UpgradeSummary"));
        Assert.Contains("if ExistingInstall then begin WizardForm.WelcomeLabel1.Caption := CustomMessage('UpgradeHeading'); Mission.Caption := CustomMessage('UpgradeMission');", Body("LayOutWelcomePage"));
        Assert.Contains("SetupText.Caption := CustomMessage('UpgradeSetup'); SetupText.AdjustHeight;", Body("LayOutWelcomePage"));
        Assert.Contains("NewStep(2, StepWidth, 'setup', CustomMessage('UpgradeStep'), CustomMessage('UpgradeDetails'));", Body("CreateReadyPage"));
        Assert.Empty(BlocksAround("LayOutReadyPage", "if ExistingInstall then begin WizardForm.PageNameLabel.Caption := CustomMessage('UpgradeReadyHeading'); " +
            "WizardForm.PageDescriptionLabel.Caption := CustomMessage('UpgradeReadySummary'); end;"));
        Assert.Empty(BlocksAround("LayOutFinishedPage", "if WizardForm.YesRadio.Visible then Exit;"));
        Assert.Contains("Result := not FinishAtRestart;", Body("StartsNow"));
        Assert.Contains("else if ExistingInstall then begin WizardForm.FinishedHeadingLabel.Caption := CustomMessage('UpgradeFinished'); " +
            "WizardForm.FinishedLabel.Caption := CustomMessage('UpgradeSummary') + #13#10; end else", Body("LayOutFinishedPage"));
    }

    [Fact]
    public void TheWizardLaysOutItsPagesWhenTheyShow()
    {
        Assert.Equal(["ExistingInstall := RegKeyExists(HKLM, UninstallEntryKey)", "LayOutWelcomePage", "CreateReadyPage",
            "WaitPage := CreateOutputProgressPage('Closing the app', 'Setup waits for the app to close before replacing its files.')"], Block("InitializeWizard"));
        Assert.Equal(["case CurPageID of wpReady: LayOutReadyPage; wpFinished: LayOutFinishedPage; end"], Block("CurPageChanged"));
    }

    [Fact]
    public void ThePanelsWordsAreInFixedColoursOnItsFixedBackground()
    {
        // The panel's background is a fixed light violet, so its words must not take the page's text colour, which a
        // high-contrast theme can make white: the title in violet, the sentence in the design's ink #1F2328.
        Assert.Equal(0x28231F, Convert.ToInt32(Assert.Single(Regex.Matches(Code(), @"(?m)^\s*InkColor = \$([0-9A-F]{6});")).Groups[1].Value, 16));
        Assert.Equal(0xFFF3F3, Convert.ToInt32(Assert.Single(Regex.Matches(Code(), @"(?m)^\s*SafeBackColor = \$([0-9A-F]{6});")).Groups[1].Value, 16));
        // The panel's two labels, each in its colour, then each on the panel's background.
        Assert.Equal(2, Regex.Matches(Body("CreateReadyPage"), @"NewLabel\(SafePanel, ").Count);
        Assert.Empty(BlocksAround("CreateReadyPage", "SafeTitle := NewLabel(SafePanel, TextLeft, ScaleY(12), PageWidth - TextLeft - ScaleX(14), " +
            "CustomMessage('ReadySafeTitle'), True, SafeColor); " +
            "SafeText := NewLabel(SafePanel, TextLeft, 0, SafeTitle.Width, CustomMessage('ReadySafeText'), False, InkColor); " +
            "if IsBetaBuild then begin SafeTitle.Caption := CustomMessage('BetaResetTitle'); SafeTitle.AdjustHeight; " +
            "SafeText.Caption := CustomMessage('BetaResetWarning'); end; " +
            "SafeTitle.Color := SafeBackColor; SafeText.Color := SafeBackColor;"));
        Assert.Empty(BlocksAround("CreateReadyPage", "SafePanel.Color := SafeBackColor;"));
    }

    [Fact]
    public void EveryIconTheReadyPageCanAskForIsThereAtItsSize()
    {
        string script = Code();
        // The icons the script asks for: the steps' (NewStep's name, at StepIconSize) and the others' (NewIcon's name and size).
        var asked = Regex.Matches(script, @"NewStep\(\d, StepWidth, '(\w+)'").Select(m => (Name: m.Groups[1].Value, Base: Number("StepIconSize")))
            .Concat(Regex.Matches(script, @"NewIcon\([^;']*'(\w+)', (\w+IconSize)").Select(m => (Name: m.Groups[1].Value, Base: Number(m.Groups[2].Value))))
            .Distinct().OrderBy(i => i.Name).ToList();
        Assert.Equal(new[] { "install", "next", "safe", "setup", "tray" }, asked.Select(i => i.Name));

        // The sizes the script picks from (StoredIconSize): Base scaled as Setup scales it at 100 to 200% (Base times the
        // font's height over 15, to the nearest pixel); and the file names it asks for (NewIcon).
        Assert.Equal(FontHeights[0], Number("FontHeightAt100"));
        Assert.Equal(["case Level of 0: Result := FontHeightAt100; 1: Result := 20; 2: Result := 25; 3: Result := 30; else Result := 32; end"],
            Block("StoredFontHeight"));
        Assert.Equal(["Level := 0", "Result := Base", "while (Result < Size) and (Level < 4) do begin Level := Level + 1; " +
            "Result := (2 * Base * StoredFontHeight(Level) + FontHeightAt100) div (2 * FontHeightAt100); end"], Block("StoredIconSize"));
        Assert.Empty(BlocksAround("NewIcon", "Size := ScaleX(Base); Stored := StoredIconSize(Base, Size); FileName := Format('ready-%s-%d.png', [Name, Stored]);"));

        string folder = Path.Combine(RepoDir(), "installer", "ready");
        var expected = new List<string>();
        foreach (var (name, size) in asked)
            foreach (int height in FontHeights)
            {
                int pixels = (int)Math.Round(size * height / 15.0, MidpointRounding.AwayFromZero); // ScaleX's MulDiv
                string file = $"ready-{name}-{pixels}.png";
                expected.Add(file);
                Assert.True(File.Exists(Path.Combine(folder, file)), file + " is missing from installer/ready");
                Assert.Equal((pixels, pixels), PngSize(Path.Combine(folder, file)));
            }
        // Nothing else there: every file in the folder is packed into the setup.
        Assert.Equal(expected.Order(), Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order());
    }

    [Fact]
    public void TheIconsAreUnpackedFirstAndCanNeverStopTheSetup()
    {
        // First in [Files], and never installed: with solid compression, unpacking one file means unpacking every file
        // above it first.
        string firstSource = Regex.Match(Section("Files"), @"(?m)^Source: .*$").Value.TrimEnd('\r');
        Assert.Equal(@"Source: ""ready\*.png""; Flags: dontcopy", firstSource);
        // Unpacked and loaded only inside NewIcon's try: an icon that cannot be shown is logged and left out.
        string code = UninstallerTests.OneLine(Code());
        Assert.Single(Regex.Matches(code, @"\bExtractTemporaryFile\("));
        Assert.Empty(BlocksAround("NewIcon", "try if not FileExists(Path) then ExtractTemporaryFile(FileName); Result.PngImage.LoadFromFile(Path); " +
            "except Log('The Ready page''s icon ' + FileName + ' could not be shown: ' + GetExceptionMessage); end;"));
    }

    [Fact]
    public void TheInstallerTestReadsTheLinesThePagesLog()
    {
        // ci/installer-e2e.ps1 finds the pages' log lines by these patterns; each must match the line the script writes.
        string script = File.ReadAllText(Path.Combine(RepoDir(), "ci", "installer-e2e.ps1"));
        foreach (var (variable, routine, fields) in new[] { ("welcomeLine", "LayOutWelcomePage", 3), ("readyLine", "LayOutReadyPage", 7) })
        {
            string pattern = ScriptCode.PowerShellVariable(script, variable); // its one "$name = '...'" in its code
            // The routine's one log line, a statement of its own body (under no condition).
            var format = Regex.Match(Assert.Single(Block(routine), s => s.StartsWith("Log(Format('", StringComparison.Ordinal)), @"^Log\(Format\('([^']+)'");
            Assert.True(format.Success, routine + " logs no line");
            int n = 0;
            string written = Regex.Replace(format.Groups[1].Value, "%d", _ => (100 + n++).ToString());
            Assert.Equal(fields, n);
            var read = Regex.Match(written, pattern);
            Assert.True(read.Success, $"${variable} does not match what {routine} logs: {written}");
            Assert.Equal(fields + 1, read.Groups.Count);
            Assert.Equal(Enumerable.Range(100, fields).Select(i => i.ToString()), Enumerable.Range(1, fields).Select(i => read.Groups[i].Value));
        }
        // And it is the icons' own log line that it looks for.
        Assert.Equal(["try ... except"], BlocksAround("NewIcon", "Log('The Ready page''s icon ' + FileName + ' could not be shown: ' + GetExceptionMessage);"));
        // Each of the three checks is a statement of the script's top level, its condition as written here, with its
        // CHECK-RAN marker next (CheckMarkerTests): an edit of the check line fails this, and a run of the installer's CI job
        // that skips it fails.
        Assert.True(ScriptCode.CheckThenMarker(script, "Assert-True ($welcome.Success -and [int]$welcome.Groups[3].Value -le [int]$welcome.Groups[2].Value) \"",
            "installer-welcome-page-fits"), "the Welcome page's check is not a statement of its own with its marker next");
        Assert.True(ScriptCode.CheckThenMarker(script, "Assert-True $fits \"", "installer-ready-page-fits"), "the Ready page's check is not a statement of its own with its marker next");
        Assert.True(ScriptCode.CheckThenMarker(script, @"Assert-True ($installLog -notmatch ""The Ready page's icon \S+ could not be shown"") '",
            "installer-every-icon-shown"), "the icons' check is not a statement of its own with its marker next");
    }

    /// <summary>
    /// Inno Setup's compiler reads every line whose first character other than one up to #32 is "[" as a section's
    /// header, in [Code] too: such a line in the code stops the build ("Invalid section tag"), or, written as one, ends
    /// [Code] there ("[Name]" starts that section, "[/Code]" ends this one). Its preprocessor (ISPP) reads every line whose
    /// first character other than #1 to #32 is "#" as one of its directives, in [Code] too, and takes it out of the
    /// script: the code can compile without that line. Both get the script's lines as Inno Setup reads the file, each
    /// ending at a CR LF, a CR or an LF (<see cref="UninstallerTests.IssLines"/>), and the preprocessor joins none of
    /// them to the next (<see cref="UninstallerTests.CodeSectionOf"/> fails on a line it would join: one longer than two
    /// characters that ends in white space and a backslash). So no line after the [Code] header, to the end of the
    /// script, begins with either (<see cref="CodeLinesTakenForAHeaderOrADirective"/>), and [Code] is the script's last
    /// section: a list in brackets (a Format call's, say) opens on the line before.
    /// </summary>
    [Fact]
    public void NoLineOfTheCodeBeginsWithABracketOrAHash() =>
        Assert.Empty(CodeLinesTakenForAHeaderOrADirective(Script()));

    /// <summary>
    /// The lines of a setup script after its [Code] header, to the end of the script, that Inno Setup's compiler takes
    /// for a section's header (its first character other than one up to #32 is "[") or its preprocessor for a directive
    /// (<see cref="UninstallerTests.IsDirectiveLine"/>), each with its number.
    /// </summary>
    internal static List<string> CodeLinesTakenForAHeaderOrADirective(string script)
    {
        var lines = UninstallerTests.CodeLinesOf(script);
        var misread = new List<string>();
        for (int i = 1; i < lines.Count; i++)
            if (UninstallerTests.IsccTrim(lines[i].Text).StartsWith('[') || UninstallerTests.IsDirectiveLine(lines[i].Text))
                misread.Add($"line {lines[i].Number}: {lines[i].Text}");
        return misread;
    }

    [Theory]
    [InlineData(58, 7)]
    [InlineData(77, 9)]
    [InlineData(97, 12)]
    [InlineData(124, 15)]
    public void TheCornerImageHasAnEvenTransparentMargin(int side, int margin)
    {
        string file = $"poolwatch-small-{side}x{side}.png";
        Assert.Contains(file, Entry("Setup", "WizardSmallImageFile").Split(','));
        using var image = new Bitmap(Path.Combine(RepoDir(), "installer", file));
        Assert.Equal((side, side), (image.Width, image.Height));

        int left = side, top = side, right = -1, bottom = -1;
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                if (image.GetPixel(x, y).A == 0) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }

        Assert.True(left <= right && top <= bottom, file + " has no visible artwork");
        Assert.Equal((Left: margin, Top: margin, Right: margin, Bottom: margin),
            (Left: left, Top: top, Right: side - 1 - right, Bottom: side - 1 - bottom));
    }

    [Fact]
    public void TheSideAndCornerImagesAreThereAtTheSizesTheirNamesSay()
    {
        foreach (string directive in new[] { "WizardImageFile", "WizardSmallImageFile" })
        {
            string[] files = Entry("Setup", directive).Split(',');
            Assert.NotEmpty(files);
            foreach (string file in files)
            {
                var size = Regex.Match(file, @"-(\d+)x(\d+)\.png$");
                Assert.True(size.Success, file);
                Assert.Equal((int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value)), PngSize(Path.Combine(RepoDir(), "installer", file)));
            }
        }
    }
}
