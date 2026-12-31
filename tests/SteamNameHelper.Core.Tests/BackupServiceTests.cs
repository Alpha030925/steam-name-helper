using Xunit;

namespace SteamNameHelper.Core.Tests;

public class BackupServiceTests
{
    [Fact]
    public void CreateListRestoreDelete()
    {
        using var temp = new TempDir();
        string fileA = temp.WriteFile("steam/appmanifest_730.acf", "原始 A");
        string fileB = temp.WriteFile("steam/appcache/appinfo.vdf", "原始 B");
        var backups = new BackupService(temp.Combine("data"));

        BackupInfo info = backups.CreateBackup(new[] { fileA, fileB }, "测试备份");
        Assert.Equal(2, info.FileCount);
        Assert.True(info.SizeBytes > 0);
        Assert.Equal("测试备份", info.Description);
        Assert.True(Directory.Exists(info.DirectoryPath));

        IReadOnlyList<BackupInfo> listed = backups.ListBackups();
        Assert.Single(listed);
        Assert.Equal(info.Id, listed[0].Id);

        // 修改并删除原文件后还原。
        File.WriteAllText(fileA, "被改掉");
        File.Delete(fileB);
        backups.RestoreBackup(info.Id);
        Assert.Equal("原始 A", File.ReadAllText(fileA));
        Assert.Equal("原始 B", File.ReadAllText(fileB));

        backups.DeleteBackup(info.Id);
        Assert.Empty(backups.ListBackups());
        Assert.False(Directory.Exists(info.DirectoryPath));
    }

    [Fact]
    public void CreateBackupMissingSource_Throws()
    {
        using var temp = new TempDir();
        var backups = new BackupService(temp.Path);
        Assert.Throws<SteamDataException>(() =>
            backups.CreateBackup(new[] { temp.Combine("missing.acf") }, "x"));
        Assert.Throws<SteamDataException>(() =>
            backups.CreateBackup(Array.Empty<string>(), "x"));
        Assert.Empty(backups.ListBackups()); // 失败不留半成品
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("")]
    public void BackupIdTraversalRejected(string backupId)
    {
        using var temp = new TempDir();
        var backups = new BackupService(temp.Path);
        Assert.Throws<SteamDataException>(() => backups.RestoreBackup(backupId));
        Assert.Throws<SteamDataException>(() => backups.DeleteBackup(backupId));
    }

    [Fact]
    public void ManifestTamperedTraversalRejected()
    {
        using var temp = new TempDir();
        string file = temp.WriteFile("target.txt", "内容");
        var backups = new BackupService(temp.Combine("data"));
        BackupInfo info = backups.CreateBackup(new[] { file }, "x");

        string manifestPath = Path.Combine(info.DirectoryPath, "manifest.json");
        string manifest = File.ReadAllText(manifestPath);
        // 把相对路径篡改为穿越到备份目录之外。
        string tampered = manifest.Replace("files", "../..");
        Assert.NotEqual(manifest, tampered);
        File.WriteAllText(manifestPath, tampered);

        Assert.Throws<SteamDataException>(() => backups.RestoreBackup(info.Id));
    }

    [Fact]
    public void ManifestTamperedRelativeOriginalPathRejected()
    {
        using var temp = new TempDir();
        string file = temp.WriteFile("target.txt", "内容");
        var backups = new BackupService(temp.Combine("data"));
        BackupInfo info = backups.CreateBackup(new[] { file }, "x");

        string manifestPath = Path.Combine(info.DirectoryPath, "manifest.json");
        string manifest = File.ReadAllText(manifestPath);
        string tampered = manifest.Replace(file.Replace("\\", "\\\\"), "relative/target.txt");
        Assert.NotEqual(manifest, tampered);
        File.WriteAllText(manifestPath, tampered);

        Assert.Throws<SteamDataException>(() => backups.RestoreBackup(info.Id));
    }

    [Fact]
    public void ListBackupsSkipsCorruptDirectory()
    {
        using var temp = new TempDir();
        string file = temp.WriteFile("a.txt", "内容");
        var backups = new BackupService(temp.Combine("data"));
        backups.CreateBackup(new[] { file }, "好的");
        string corruptDir = Path.Combine(temp.Path, "data", "backups", "20270101-000000-000");
        Directory.CreateDirectory(corruptDir);
        File.WriteAllText(Path.Combine(corruptDir, "manifest.json"), "{ 损坏");

        IReadOnlyList<BackupInfo> listed = backups.ListBackups();
        Assert.Single(listed);
        Assert.Equal("好的", listed[0].Description);
    }

    [Fact]
    public void RestoreMissingBackup_Throws()
    {
        using var temp = new TempDir();
        var backups = new BackupService(temp.Path);
        Assert.Throws<SteamDataException>(() => backups.RestoreBackup("20270101-000000-000"));
        Assert.Throws<SteamDataException>(() => backups.DeleteBackup("20270101-000000-000"));
    }
}
