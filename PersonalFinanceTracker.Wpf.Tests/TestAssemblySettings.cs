using Xunit;

// Tests temporarily set process environment variables to pin a test DB path.
// Running them concurrently can leak those changes into WPF integration tests.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
