using Vise.Env.Ssh;

namespace Vise.Env.Tests;

/// <summary>What the SSH side builds without a server: quoting for the remote shell and remote paths.</summary>
public sealed class SshQuotingTests
{
    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("it's", @"'it'\''s'")]
    [InlineData("$(rm -rf ~); `x` \"y\"", "'$(rm -rf ~); `x` \"y\"'")]
    [InlineData("", "''")]
    public void A_quoted_text_reaches_the_remote_shell_as_one_literal_word(string text, string quoted) =>
        Assert.Equal(quoted, SshShell.Quote(text));

    [Theory]
    [InlineData("/area", "a/b.cs", "/area/a/b.cs")]
    [InlineData("/area/", "x", "/area/x")]
    [InlineData("/", "x", "/x")]
    public void Remote_paths_join_with_one_slash(string folder, string path, string joined) =>
        Assert.Equal(joined, SftpTree.Join(folder, path));

    [Theory]
    [InlineData("/area/lock", "/area")]
    [InlineData("/area", "/")]
    [InlineData("/area/lock/", "/area")]
    public void The_parent_of_a_remote_path_is_its_folder(string path, string parent) =>
        Assert.Equal(parent, SftpTree.Parent(path));
}
