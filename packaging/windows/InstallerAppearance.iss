{ Keep layout and DPI scaling with the standard Windows wizard. No fixed-size custom buttons. }
procedure InitializeInstallerAppearance();
begin
  if ActiveLanguage = 'chinesesimplified' then
  begin
    WizardForm.WelcomeLabel1.Caption := '欢迎安装' + #13#10 + 'Nebula Launcher';
    WizardForm.WelcomeLabel2.Caption :=
      '用六边形磁贴整理应用，让常用程序触手可及。' + #13#10#13#10 +
      '安装向导将帮助你选择安装位置并创建快捷方式。升级会保留已有设置和布局。' + #13#10#13#10 +
      '需要 .NET 10 桌面运行时（x64）。如果电脑尚未安装兼容版本，点击“安装”后将从微软下载并安装。';
    WizardForm.FinishedHeadingLabel.Caption := '安装完成';
    WizardForm.FinishedLabel.Caption :=
      'Nebula Launcher 已准备就绪。' + #13#10#13#10 +
      '可以从开始菜单打开启动器，或在下方选择立即打开。';
  end
  else
  begin
    WizardForm.WelcomeLabel1.Caption := 'Welcome to' + #13#10 + 'Nebula Launcher';
    WizardForm.WelcomeLabel2.Caption :=
      'Organize your apps with hexagonal tiles and keep everyday tools close at hand.' + #13#10#13#10 +
      'Choose an install location and shortcuts. Upgrades preserve your settings and layouts.' + #13#10#13#10 +
      '.NET 10 Desktop Runtime (x64) is required. If a compatible version is missing, Setup downloads it from Microsoft after you click Install.';
    WizardForm.FinishedHeadingLabel.Caption := 'Ready to launch';
    WizardForm.FinishedLabel.Caption :=
      'Nebula Launcher is installed.' + #13#10#13#10 +
      'Open it from the Start menu, or choose to launch it below.';
  end;
end;
