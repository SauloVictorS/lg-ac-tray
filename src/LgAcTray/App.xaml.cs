// O app: uma instância só, sem janela principal. Liga a bandeja, o painel, os atalhos globais e a
// leitura periódica do estado.

using System.Threading;
using System.Windows;
using System.Windows.Threading;
using LgAcTray.Services;
using LgAcTray.UI;
using Microsoft.Win32;

namespace LgAcTray;

public partial class App : Application
{
    const string NomeMutex = "LgAcTray.Instancia";
    const string NomeSinal = "LgAcTray.Mostrar";

    Mutex? _mutex;
    EventWaitHandle? _sinal;
    AppConfig _config = null!;
    AcService _svc = null!;
    PanelWindow _painel = null!;
    TrayIcon _bandeja = null!;
    HotKeys _atalhos = null!;
    DispatcherTimer _leitura = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var i = Array.IndexOf(e.Args, "--gerar-icone");
        if (i >= 0 && i + 1 < e.Args.Length)
        {
            IconRenderer.SalvarIco(e.Args[i + 1]);
            Shutdown();
            return;
        }

        // --demo: aparelhos de mentira (DemoApi), ao lado de uma instância normal se houver.
        var demo = e.Args.Contains("--demo");
        var sufixo = demo ? ".Demo" : "";

        // Uma instância só: a segunda pede à primeira que abra o painel e sai.
        _mutex = new Mutex(true, NomeMutex + sufixo, out var primeira);
        if (!primeira)
        {
            try { EventWaitHandle.OpenExisting(NomeSinal + sufixo).Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }
        _sinal = new EventWaitHandle(false, EventResetMode.AutoReset, NomeSinal + sufixo);
        ThreadPool.RegisterWaitForSingleObject(_sinal, (_, _) => Dispatcher.BeginInvoke(() => _painel.Mostrar(perto: false)), null, Timeout.Infinite, false);

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Erro("erro não tratado", ex.Exception);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Erro("tarefa", ex.Exception);
            ex.SetObserved();
        };

        // O menu da bandeja é do Windows Forms: sem esta ponte, o laço de mensagens do WPF não passa
        // pelos filtros do Forms, e o menu não abre os submenus nem fecha ao clicar fora.
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();

        _config = AppConfig.Carregar();
        try { AutoStart.Corrigir(); }
        catch (Exception ex) { Log.Erro("autostart", ex); }

        _svc = new AcService(_config, demo);
        _atalhos = new HotKeys();
        var settings = new SettingsView(_svc, _config, _atalhos.Registrar);
        _painel = new PanelWindow(_svc, _config, settings);
        _bandeja = new TrayIcon(_svc, config => _painel.Mostrar(perto: false, config), () => _painel.Alternar(perto: true), Sair);

        _atalhos.Pressionado += Atalho;
        var falhas = _atalhos.Registrar(_config.Atalhos);
        if (falhas.Count > 0) _bandeja.Avisar(string.Join("\n", falhas), ok: false);

        _leitura = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_config.IntervaloSegundos) };
        _leitura.Tick += (_, _) => _ = _svc.AtualizarAsync();
        _leitura.Start();
        SystemEvents.PowerModeChanged += (_, ev) =>
        {
            // Depois de acordar, a rede demora um pouco a voltar.
            if (ev.Mode == PowerModes.Resume)
                Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(8));
                    await _svc.AtualizarAsync();
                });
        };

        Log.Info(demo ? "iniciado (demonstração)" : "iniciado");
        _ = _svc.AtualizarAsync(listaNova: true);
        if (!_svc.TemToken) _painel.Mostrar(perto: false, config: true);
        else if (demo || e.Args.Contains("--abrir")) _painel.Mostrar(perto: false);
    }

    async void Atalho(Atalho a)
    {
        if (a.Acao == Acao.Painel)
        {
            if (_painel.IsVisible) _painel.Esconder();
            else _painel.Mostrar(perto: false);
            return;
        }
        var (texto, ok) = await _svc.ExecutarAsync(a.Acao, a.Aparelho);
        _bandeja.Avisar(texto, ok);
    }

    void Sair()
    {
        _leitura.Stop();
        _atalhos.Dispose();
        _bandeja.Dispose();
        _painel.Close();
        Log.Info("encerrado");
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _sinal?.Dispose();
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }
}
