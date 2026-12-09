using DictaMeeting.AI.Services;
using DictaMeeting.App.ViewModels;
using DictaMeeting.Audio.Services;
using DictaMeeting.Diarization.Pipeline;
using DictaMeeting.Diarization.Services;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Infrastructure.Security;
using DictaMeeting.Meetings.Exporters;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Services;
using DictaMeeting.Transcription.Services;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>
/// Listas de modelos de IA que el usuario mantiene por servidor (OpenRouter y servidor personalizado)
/// y elección de servidor y modelo al generar el acta.
/// </summary>
public class AiModelListTests
{
    // ------------------------------------------------------------ Lista de modelos

    [Fact]
    public void OpenRouterList_AddsValidIdentifier_AndClearsInput()
    {
        var list = new AiModelListViewModel("OpenRouter", requiresOpenRouterFormat: true);
        var changes = 0;
        list.ModelsChanged += (_, _) => changes++;

        list.Input = "  anthropic/claude-sonnet-5.5 ";
        list.SubmitCommand.Execute(null);

        Assert.Equal(new[] { "anthropic/claude-sonnet-5.5" }, list.Models);
        Assert.Equal(string.Empty, list.Input);
        Assert.Equal(string.Empty, list.ErrorMessage);
        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("claude-sonnet")]
    [InlineData("/claude")]
    [InlineData("anthropic/claude sonnet")]
    public void OpenRouterList_RejectsInvalidIdentifier(string input)
    {
        var list = new AiModelListViewModel("OpenRouter", requiresOpenRouterFormat: true);

        list.Input = input;
        list.SubmitCommand.Execute(null);

        Assert.Empty(list.Models);
        Assert.NotEmpty(list.ErrorMessage);
    }

    [Fact]
    public void OpenRouterList_AcceptsVariantSuffix()
    {
        var list = new AiModelListViewModel("OpenRouter", requiresOpenRouterFormat: true);

        list.Input = "nvidia/nemotron-3.5-super-vl:free";
        list.SubmitCommand.Execute(null);

        Assert.Single(list.Models);
    }

    [Fact]
    public void List_RejectsDuplicate_IgnoringCase()
    {
        var list = new AiModelListViewModel("OpenRouter", requiresOpenRouterFormat: true);
        list.Load(new[] { "openai/gpt-6.2-sol" });

        list.Input = "OpenAI/GPT-6.2-sol";
        list.SubmitCommand.Execute(null);

        Assert.Single(list.Models);
        Assert.NotEmpty(list.ErrorMessage);
    }

    [Fact]
    public void CustomList_AcceptsFreeName_ButNotSpaces()
    {
        var list = new AiModelListViewModel("CustomServer", requiresOpenRouterFormat: false);

        list.Input = "Qwen3.8";
        list.SubmitCommand.Execute(null);
        list.Input = "qwen 3";
        list.SubmitCommand.Execute(null);

        Assert.Equal(new[] { "Qwen3.8" }, list.Models);
        Assert.NotEmpty(list.ErrorMessage);
    }

    [Fact]
    public void Edit_ReplacesInPlace_AndReportsRename()
    {
        var list = new AiModelListViewModel("CustomServer", requiresOpenRouterFormat: false);
        list.Load(new[] { "a", "qwen3.8", "c" });
        list.SelectedModel = "qwen3.8";
        (string OldId, string NewId)? renamed = null;
        list.ModelRenamed += (_, e) => renamed = e;

        list.BeginEditCommand.Execute("qwen3.8");
        Assert.True(list.IsEditing);
        Assert.Equal("qwen3.8", list.Input);

        list.Input = "qwen3.8-27b";
        list.SubmitCommand.Execute(null);

        Assert.Equal(new[] { "a", "qwen3.8-27b", "c" }, list.Models);
        Assert.False(list.IsEditing);
        Assert.Equal(("qwen3.8", "qwen3.8-27b"), renamed);
        Assert.Equal("qwen3.8-27b", list.SelectedModel);
    }

    [Fact]
    public void Edit_AllowsChangingOnlyTheCase_OfTheSameModel()
    {
        var list = new AiModelListViewModel("CustomServer", requiresOpenRouterFormat: false);
        list.Load(new[] { "qwen" });

        list.BeginEditCommand.Execute("qwen");
        list.Input = "Qwen";
        list.SubmitCommand.Execute(null);

        Assert.Equal(new[] { "Qwen" }, list.Models);
    }

    [Fact]
    public void CancelEdit_KeepsTheList()
    {
        var list = new AiModelListViewModel("CustomServer", requiresOpenRouterFormat: false);
        list.Load(new[] { "qwen" });

        list.BeginEditCommand.Execute("qwen");
        list.Input = "otro";
        list.CancelEditCommand.Execute(null);

        Assert.Equal(new[] { "qwen" }, list.Models);
        Assert.False(list.IsEditing);
        Assert.Equal(string.Empty, list.Input);
    }

    [Fact]
    public void Delete_AsksFirst_AndOnlyRemovesWhenConfirmed()
    {
        var list = new AiModelListViewModel("OpenRouter", requiresOpenRouterFormat: true);
        list.Load(new[] { "openai/gpt-6.2-sol", "anthropic/claude-haiku-5.5" });
        string? asked = null;
        var answer = false;
        list.ConfirmDelete = model => { asked = model; return answer; };

        list.DeleteCommand.Execute("openai/gpt-6.2-sol");
        Assert.Equal("openai/gpt-6.2-sol", asked);
        Assert.Equal(2, list.Models.Count);

        answer = true;
        list.DeleteCommand.Execute("openai/gpt-6.2-sol");
        Assert.Equal(new[] { "anthropic/claude-haiku-5.5" }, list.Models);
    }

    [Fact]
    public void Load_SkipsBlanksAndDuplicates()
    {
        var list = new AiModelListViewModel("CustomServer", requiresOpenRouterFormat: false);

        list.Load(new[] { "qwen", " ", "QWEN", "llama" });

        Assert.Equal(new[] { "qwen", "llama" }, list.Models);
    }

    // ------------------------------------------------------------ MainViewModel

    private sealed class Context : IDisposable
    {
        public required MainViewModel Vm { get; init; }
        public required MeetingService MeetingService { get; init; }
        public required UserSettingsService Settings { get; init; }
        public required string TempFile { get; init; }

        public void Dispose()
        {
            try { File.Delete(TempFile); } catch { /* bloqueo transitorio */ }
        }
    }

    private static Context CreateContext(UserSettings seed)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"dictameeting_aimodels_test_{Guid.NewGuid():N}.json");
        var settingsService = new UserSettingsService(tempFile);
        seed.UiLanguage ??= "es";
        settingsService.SaveSettings(seed);

        var repo = new TwoPassModelSelectionTests.DummyMeetingRepository();
        var meetingService = new MeetingService(repo);
        var secureStorage = new WindowsDpapiSecureStorageService();
        var vm = new MainViewModel(
            meetingService,
            new DocumentExporter(),
            repo,
            new AudioDeviceService(),
            new MockAudioCaptureService(),
            new TwoPassModelSelectionTests.DummyModelManager(),
            new MockTranscriptionService(),
            new TwoPassModelSelectionTests.DummyLivePipeline(),
            new PyAnnoteCommunity1DiarizationService(),
            new SpeakerTranscriptAligner(),
            new OpenRouterActaService(new HttpClient(), secureStorage),
            secureStorage,
            settingsService);

        return new Context { Vm = vm, MeetingService = meetingService, Settings = settingsService, TempFile = tempFile };
    }

    [Fact]
    public void FirstRun_StartsWithDefaultOpenRouterModels_AndEmptyCustomList()
    {
        using var ctx = CreateContext(new UserSettings());

        Assert.Equal(OpenRouterActaService.DefaultModelIds, ctx.Vm.OpenRouterModelList.Models);
        Assert.Empty(ctx.Vm.CustomServerModelList.Models);
        Assert.Equal(MainViewModel.OpenRouterProviderId, ctx.Vm.SelectedActaProviderId);
        Assert.Equal(OpenRouterActaService.DefaultModelIds[0], ctx.Vm.SelectedActaModel);
    }

    [Fact]
    public void LegacySettings_SingleCustomModel_BecomesTheCustomList_AndStaysSelected()
    {
        using var ctx = CreateContext(new UserSettings
        {
            CustomAiEndpoint = "https://servidor.local/v1",
            CustomAiModel = "Qwen3.8",
            SelectedAiModelId = OpenAiCompatibleActaService.CustomServerModelId
        });

        Assert.Equal(new[] { "Qwen3.8" }, ctx.Vm.CustomServerModelList.Models);
        Assert.True(ctx.Vm.IsActaCustomServerSelected);
        Assert.Equal("Qwen3.8", ctx.Vm.SelectedActaModel);
    }

    [Fact]
    public void ChangingServer_ShowsThatServersModels_AndRemembersLastChoiceOfEach()
    {
        using var ctx = CreateContext(new UserSettings
        {
            OpenRouterModels = new List<string> { "openai/gpt-6.2-sol", "anthropic/claude-sonnet-5.5" },
            CustomAiModels = new List<string> { "qwen3.8", "llama-4" }
        });
        var vm = ctx.Vm;

        vm.SelectedActaModel = "anthropic/claude-sonnet-5.5";
        vm.SelectedActaProviderId = MainViewModel.CustomServerProviderId;

        Assert.Same(vm.CustomServerModelList.Models, vm.ActaProviderModels);
        Assert.Equal("qwen3.8", vm.SelectedActaModel);

        vm.SelectedActaModel = "llama-4";
        vm.SelectedActaProviderId = MainViewModel.OpenRouterProviderId;

        Assert.Same(vm.OpenRouterModelList.Models, vm.ActaProviderModels);
        Assert.Equal("anthropic/claude-sonnet-5.5", vm.SelectedActaModel);

        var saved = ctx.Settings.LoadSettings();
        Assert.Equal(MainViewModel.OpenRouterProviderId, saved.SelectedActaProvider);
        Assert.Equal("anthropic/claude-sonnet-5.5", saved.SelectedOpenRouterModel);
        Assert.Equal("llama-4", saved.CustomAiModel);
    }

    [Fact]
    public void EditingAndDeletingModels_IsSaved_AndKeepsTheSelectionValid()
    {
        using var ctx = CreateContext(new UserSettings
        {
            OpenRouterModels = new List<string> { "openai/gpt-6.2-sol", "openai/gpt-6.1-terra" },
            SelectedOpenRouterModel = "openai/gpt-6.2-sol"
        });
        var vm = ctx.Vm;
        vm.ConfirmHandler = _ => ConfirmResult.Confirm;

        // Renombrar el modelo elegido lo mantiene elegido con el nombre nuevo
        vm.OpenRouterModelList.BeginEditCommand.Execute("openai/gpt-6.2-sol");
        vm.OpenRouterModelList.Input = "openai/gpt-6.2-sol-pro";
        vm.OpenRouterModelList.SubmitCommand.Execute(null);
        Assert.Equal("openai/gpt-6.2-sol-pro", vm.SelectedActaModel);

        // Añadir uno nuevo se guarda
        vm.OpenRouterModelList.Input = "nvidia/nemotron-3.5-super-vl";
        vm.OpenRouterModelList.SubmitCommand.Execute(null);

        // Eliminar el elegido pasa al primero que queda
        vm.OpenRouterModelList.DeleteCommand.Execute("openai/gpt-6.2-sol-pro");
        Assert.Equal("openai/gpt-6.1-terra", vm.SelectedActaModel);

        var saved = ctx.Settings.LoadSettings();
        Assert.Equal(new[] { "openai/gpt-6.1-terra", "nvidia/nemotron-3.5-super-vl" }, saved.OpenRouterModels);
        Assert.Equal("openai/gpt-6.1-terra", saved.SelectedOpenRouterModel);
    }

    [Fact]
    public void DeletingTheLastModel_LeavesNoSelection_AndAddingOneSelectsIt()
    {
        using var ctx = CreateContext(new UserSettings
        {
            CustomAiModels = new List<string> { "qwen3.8" },
            SelectedActaProvider = MainViewModel.CustomServerProviderId
        });
        var vm = ctx.Vm;
        vm.ConfirmHandler = _ => ConfirmResult.Confirm;

        vm.CustomServerModelList.DeleteCommand.Execute("qwen3.8");
        Assert.Null(vm.SelectedActaModel);
        Assert.False(vm.HasActaProviderModels);

        vm.CustomServerModelList.Input = "llama-4";
        vm.CustomServerModelList.SubmitCommand.Execute(null);
        Assert.Equal("llama-4", vm.SelectedActaModel);
        Assert.True(vm.HasActaProviderModels);
    }

    [Fact]
    public void MeetingFolder_FollowsTheOpenMeeting_AfterUsingTheMinutesDialog()
    {
        using var ctx = CreateContext(new UserSettings());
        var vm = ctx.Vm;
        var first = new Meeting { Title = "Primera" };
        var second = new Meeting { Title = "Segunda" };

        ctx.MeetingService.OpenMeeting(first);
        vm.OpenActaDialogCommand.Execute(null);
        Assert.Same(first, vm.MeetingForFolder);
        vm.CloseActaDialogCommand.Execute(null);

        ctx.MeetingService.OpenMeeting(second);
        Assert.Same(second, vm.MeetingForFolder);

        // Preparando una reunión nueva todavía no hay carpeta propia
        ctx.MeetingService.Reset();
        Assert.Null(vm.MeetingForFolder);
    }

    [Fact]
    public async Task GenerateActa_WithoutModels_AsksToAddOneInSettings()
    {
        using var ctx = CreateContext(new UserSettings
        {
            CustomAiModels = new List<string>(),
            SelectedActaProvider = MainViewModel.CustomServerProviderId
        });
        var vm = ctx.Vm;
        var meeting = new Meeting { Title = "Prueba" };
        meeting.Transcript.Add(new TranscriptSegment { Text = "Hola" });
        ctx.MeetingService.OpenMeeting(meeting);
        vm.OpenActaDialogCommand.Execute(null);

        await vm.GenerateActaCommand.ExecuteAsync(null);

        Assert.True(vm.ActaNeedsAiSetup);
        Assert.NotEmpty(vm.ActaErrorMessage);
        Assert.True(vm.IsActaModalOpen);

        vm.OpenAiConfigFromActaCommand.Execute(null);

        Assert.False(vm.IsActaModalOpen);
        Assert.True(vm.IsSettingsPage);
        Assert.Equal(MainViewModel.SettingsSectionAi, vm.SettingsSection);
        Assert.Equal(MainViewModel.CustomServerProviderId, vm.SelectedAiConfigProvider);
    }
}
