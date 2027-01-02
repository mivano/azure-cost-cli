using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: Parallelization(Mode = ParallelMode.Collections)]

// Collection definition for tests that redirect Console.Out to prevent interference
[CollectionDefinition("ConsoleOutputTests", DisableParallelization = true)]
public class ConsoleOutputTestsCollection
{
}