using TotalGit.Core.Git;

namespace TotalGit.Core.Tests;

public class CodeCommentsTests
{
    [Fact]
    public void A_changed_line_comment_is_comment_only()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.cs",
            "// Adds them up.\nint Add(int a, int b) => a + b;\n",
            "// Adds two numbers.\n/// <summary>Sum.</summary>\nint Add(int a, int b) => a + b;\n"));
    }

    [Fact]
    public void A_changed_trailing_comment_is_comment_only()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.ts", "const x = 1; // one\n", "const x = 1;   // the first\n"));
    }

    [Fact]
    public void Block_comments_and_blank_lines_are_left_out()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.cs",
            "class A\n{\n    void B() { }\n}\n",
            "/*\n * A thing.\n */\nclass A\n{\n\n    void B() { } /* does nothing */\n}\n"));
    }

    [Fact]
    public void A_code_change_is_not_comment_only()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "// x\nint a = 1;\n", "// y\nint a = 2;\n"));
    }

    [Fact]
    public void Comment_markers_inside_strings_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var u = \"http://a\";\n", "var u = \"http://b\";\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var s = @\"x \"\" // a\";\n", "var s = @\"x \"\" // b\";\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.js", "const s = `a\n// one`;\n", "const s = `a\n// two`;\n"));
    }

    [Fact]
    public void A_comment_after_a_string_is_still_a_comment()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.cs", "var u = \"http://a\"; // old\n", "var u = \"http://a\"; // new\n"));
    }

    [Fact]
    public void Python_hash_comments_are_comments_but_strings_and_docstrings_are_not()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.py",
            "def f():\n    \"\"\"Doc.\"\"\"\n    return 1  # one\n",
            "def f():\n    \"\"\"Doc.\"\"\"\n    # A note.\n    return 1  # the one\n"));
        // A docstring can't be told from a string value without parsing, so changing one always shows.
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "def f():\n    \"\"\"Old.\"\"\"\n", "def f():\n    \"\"\"New.\"\"\"\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "q = {\"sql\":\n    \"\"\"SELECT 1\"\"\"\n}\n", "q = {\"sql\":\n    \"\"\"SELECT 2\"\"\"\n}\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "s = '#a'\n", "s = '#b'\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "x = \"\"\"a\"\"\"\n", "x = \"\"\"b\"\"\"\n"));
    }

    [Fact]
    public void Python_indentation_is_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "if a:\n    b()\nc()\n", "if a:\n    b()\n    c()\n"));
    }

    [Fact]
    public void Yaml_and_dockerfile_count_only_whole_line_comments()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("ci.yml", "# old\non: push\n", "  # new\non: push\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("ci.yml", "on: push # old\n", "on: push # new\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("ci.yml", "title: it's # one\n", "title: it's # two\n"));
        Assert.True(CodeComments.OnlyCommentsDiffer("Dockerfile", "# base\nFROM a\n", "FROM a\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("Dockerfile", "RUN echo a # b\n", "RUN echo a # c\n"));
    }

    [Fact]
    public void Go_raw_strings_and_csharp_interpolated_verbatim_strings_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.go", "p := `C:\\`\nu := `x // a`\n", "p := `C:\\`\nu := `x // b`\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var p = $@\"C:\\{d}\\\"; // x\nvar u = \"http://a\";\n", "var p = $@\"C:\\{d}\\\"; // x\nvar u = \"http://b\";\n"));
    }

    [Fact]
    public void Shell_strings_can_span_lines()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.sh", "echo \"one\n# two\"\n", "echo \"one\n# three\"\n"));
    }

    [Fact]
    public void Xml_and_razor_comments()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("App.axaml", "<Grid>\n  <!-- old -->\n</Grid>\n", "<Grid>\n  <!-- new\n  note -->\n</Grid>\n"));
        Assert.True(CodeComments.OnlyCommentsDiffer("Page.cshtml", "<p>Hi</p> @* old *@\n", "<p>Hi</p>\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("App.csproj", "<A>1</A>\n", "<A>2</A>\n"));
    }

    [Fact]
    public void Sql_comments_and_quotes()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("q.sql", "SELECT 1; -- old\n", "/* new */\nSELECT 1; /* newer */\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("q.sql", "SELECT 'it''s -- a';\n", "SELECT 'it''s -- b';\n"));
    }

    [Fact]
    public void PowerShell_comments()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.ps1", "<# old #>\nGet-Item x # one\n", "Get-Item x # two\n"));
    }

    [Fact]
    public void Added_and_deleted_files_are_never_comment_only()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", null, "// Nothing here yet.\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("pkg/__init__.py", null, ""));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "// Gone.\n", null));
    }

    [Fact]
    public void Whitespace_and_indentation_count()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "int a = 1; // x\n", "int a  =  1; // y\n"));
        // Moving a YAML key to another object is only an indentation change.
        Assert.False(CodeComments.OnlyCommentsDiffer("a.yml", "a:\n  b: 1\nc: 2 # x\n", "a:\n  b: 1\n  c: 2 # y\n"));
    }

    [Fact]
    public void A_python_string_passed_to_a_call_is_code_even_on_its_own_line()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py",
            "db.execute(\n    \"\"\"SELECT 1\"\"\"\n)\n",
            "db.execute(\n    \"\"\"DELETE FROM users\"\"\"\n)\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py",
            "def f():\n    \"\"\"a\"\"\".strip()\n",
            "def f():\n    \"\"\"b\"\"\".strip()\n"));
    }

    [Fact]
    public void A_removed_block_comment_still_separates_tokens()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.js", "a+/**/++b;\n", "a+++b;\n"));
    }

    [Fact]
    public void Slashes_in_a_regular_expression_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.ts", "const r = /a\\//g;\n", "const r = /a\\//i;\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.js", "if (/https?:\\/\\/x/.test(u)) go();\n", "if (/https?:\\/\\/y/.test(u)) go();\n"));
        Assert.True(CodeComments.OnlyCommentsDiffer("a.js", "const half = total / 2; // old\n", "const half = total / 2; // new\n"));
    }

    [Fact]
    public void Blank_lines_and_spaces_inside_strings_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var s = \"\"\"\n  a\n\n  b\n  \"\"\";\n", "var s = \"\"\"\n  a\n  b\n  \"\"\";\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var s = \"\"\"\"x \"\"\" // a\"\"\"\";\n", "var s = \"\"\"\"x \"\"\" // b\"\"\"\";\n"));
    }

    [Fact]
    public void Heredocs_and_yaml_block_scalars_are_never_comment_only()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("run.sh", "cat <<EOF\n# Title\nEOF\n", "cat <<EOF\n# Other\nEOF\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("ci.yml", "notes: |\n  # Title\n", "notes: |\n  # Other\n"));
    }

    [Fact]
    public void Expressions_inside_interpolated_strings_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "var s = $\"{Get(\"https://one\")}\";\n", "var s = $\"{Get(\"https://two\")}\";\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.ts", "const s = `${f(\"http://a\")}`;\n", "const s = `${f(\"http://b\")}`;\n"));
        Assert.True(CodeComments.OnlyCommentsDiffer("a.cs", "var s = $\"{{x}} {y}\"; // a\n", "var s = $\"{{x}} {y}\"; // b\n"));
    }

    [Fact]
    public void Comments_that_tools_act_on_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.go", "//go:build linux\npackage a\n", "//go:build windows\npackage a\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("run.ps1", "#Requires -Version 5\nWrite-Host a\n", "#Requires -Version 7\nWrite-Host a\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.py", "x = f()  # type: int\n", "x = f()  # type: str\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.ts", "// @ts-ignore\nf();\n", "f();\n"));
        Assert.False(CodeComments.OnlyCommentsDiffer("Dockerfile", "# syntax=docker/dockerfile:1\nFROM a\n", "FROM a\n"));
    }

    [Fact]
    public void Yaml_quoted_text_over_several_lines_is_never_comment_only()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.yml", "message: \"hello\n  # old\n  world\"\n", "message: \"hello\n  # new\n  world\"\n"));
    }

    [Fact]
    public void A_block_comment_over_lines_keeps_its_line_break()
    {
        // JavaScript ends "return" at a line break, so these differ.
        Assert.False(CodeComments.OnlyCommentsDiffer("a.js", "return /*\n*/ value;\n", "return /**/ value;\n"));
    }

    [Fact]
    public void Scripts_with_tags_are_never_comment_only()
    {
        Assert.False(CodeComments.Supports("App.tsx"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.js", "const a = <p>http://one</p>; // x\n", "const a = <p>http://two</p>; // y\n"));
    }

    [Fact]
    public void Scss_urls_are_code()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("a.scss", "a { background: url(http://x/a.png); }\n", "a { background: url(http://x/b.png); }\n"));
    }

    [Fact]
    public void Unknown_files_and_unchanged_files_are_never_comment_only()
    {
        Assert.False(CodeComments.OnlyCommentsDiffer("notes.txt", "a", "b"));
        Assert.False(CodeComments.OnlyCommentsDiffer("data.json", "{}", "{ }"));
        Assert.False(CodeComments.OnlyCommentsDiffer("a.cs", "int a;", "int a;"));
        Assert.True(CodeComments.Supports("src/Dockerfile"));
        Assert.False(CodeComments.Supports("README.md"));
    }

    [Fact]
    public void Line_endings_do_not_count()
    {
        Assert.True(CodeComments.OnlyCommentsDiffer("a.cs", "int a; // x\r\nint b;\r\n", "int a; // y\nint b;\n"));
    }
}
