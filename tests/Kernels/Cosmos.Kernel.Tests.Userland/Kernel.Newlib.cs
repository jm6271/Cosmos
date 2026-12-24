// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel
{
    private const string NewlibPath = ProgramMount + "/newlib.elf";
    private const string InputPath = ProgramMount + "/input.txt";
    private const string OutputPath = ProgramMount + "/output.txt";

    static partial void InstallNewlibFixture(ProgramFixture* fixtures)
    {
        WriteProgram(NewlibPath, fixtures[2].Image);
        WriteProgram(InputPath, "Cosmos file\n"u8);
    }

    static partial void RunNewlibFixture(bool writable)
    {
        if (writable)
        {
            RunProgram(NewlibPath, 0, ["write", OutputPath], ["COSMOS_NEWLIB_TEST=ready"]);
            return;
        }

        RunProgram(NewlibPath, 37, ["console", InputPath], ["COSMOS_NEWLIB_TEST=ready"]);
        RunProgram(NewlibPath, 37, ["console", InputPath], ["COSMOS_NEWLIB_TEST=ready"]);
    }
}
