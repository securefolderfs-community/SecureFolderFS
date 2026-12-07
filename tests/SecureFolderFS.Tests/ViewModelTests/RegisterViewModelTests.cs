using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using SecureFolderFS.Sdk.Enums;
using SecureFolderFS.Sdk.EventArguments;
using SecureFolderFS.Sdk.ViewModels.Controls;
using SecureFolderFS.Sdk.ViewModels.Controls.Authentication;
using SecureFolderFS.Shared.ComponentModel;
using SecureFolderFS.Shared.Models;
using SecureFolderFS.Shared.SecureStore;

namespace SecureFolderFS.Tests.ViewModelTests
{
    [TestFixture]
    public class RegisterViewModelTests
    {
        [Test]
        public async Task Browsing_Methods_Without_Enrolling_DoesNotRevoke()
        {
            // Arrange: credentials are pre-filled with the keys used to unlock the vault
            var (sequence, firstKey, _) = CreateUnlockSequence();
            using var registerViewModel = new RegisterViewModel(AuthenticationStage.FirstStageOnly, sequence);
            var configured = new FakeAuthenticationViewModel("windows_hello");
            var other = new FakeAuthenticationViewModel("password");

            // Act
            registerViewModel.CurrentViewModel = configured;
            await registerViewModel.RevokeCredentialsAsync(default);
            registerViewModel.CurrentViewModel = other;
            await Task.Yield();

            // Assert
            configured.RevokeCount.Should().Be(0);
            sequence.Keys.First().Should().BeSameAs(firstKey);
        }

        [Test]
        public async Task Aborting_Change_Of_First_Stage_RestoresUnlockKey()
        {
            // Arrange
            var (sequence, firstKey, secondKey) = CreateUnlockSequence();
            using var registerViewModel = new RegisterViewModel(AuthenticationStage.FirstStageOnly, sequence);
            var creation = new FakeAuthenticationViewModel("yubikey");
            registerViewModel.CurrentViewModel = creation;

            // Act
            creation.Provide(new ManagedKey(16));
            creation.Provide(new ManagedKey(16)); // A second attempt must not lose the original key
            await registerViewModel.RevokeCredentialsAsync(default);

            // Assert
            creation.RevokeCount.Should().Be(1);
            sequence.Keys.Should().Equal(firstKey, secondKey);
        }

        [Test]
        public async Task Aborting_Added_Second_Stage_RemovesIt()
        {
            // Arrange
            var firstKey = new ManagedKey(32);
            var sequence = new KeySequence();
            sequence.Add(firstKey);
            using var registerViewModel = new RegisterViewModel(AuthenticationStage.ProceedingStageOnly, sequence);
            var creation = new FakeAuthenticationViewModel("windows_hello");
            registerViewModel.CurrentViewModel = creation;

            // Act
            creation.Provide(new ManagedKey(16));
            sequence.Count.Should().Be(2);
            registerViewModel.CurrentViewModel = new FakeAuthenticationViewModel("password");
            await Task.Yield();

            // Assert
            creation.RevokeCount.Should().Be(1);
            sequence.Keys.Should().Equal(firstKey);
        }

        [Test]
        public async Task Committed_Credentials_AreNotRevoked()
        {
            // Arrange
            var (sequence, _, _) = CreateUnlockSequence();
            using var registerViewModel = new RegisterViewModel(AuthenticationStage.FirstStageOnly, sequence);
            var creation = new FakeAuthenticationViewModel("windows_hello");
            registerViewModel.CurrentViewModel = creation;
            var newKey = new ManagedKey(16);

            // Act
            creation.Provide(newKey);
            registerViewModel.MarkCommitted();
            await registerViewModel.RevokeCredentialsAsync(default);
            registerViewModel.CurrentViewModel = null;
            await Task.Yield();

            // Assert
            creation.RevokeCount.Should().Be(0);
            sequence.Keys.First().Should().BeSameAs(newKey);
        }

        private static (KeySequence Sequence, IKeyUsage First, IKeyUsage Second) CreateUnlockSequence()
        {
            var first = new ManagedKey(32);
            var second = new ManagedKey(16);
            var sequence = new KeySequence();
            sequence.Add(first);
            sequence.Add(second);

            return (sequence, first, second);
        }

        private sealed class FakeAuthenticationViewModel(string id) : AuthenticationViewModel(id)
        {
            public int RevokeCount { get; private set; }

            public override bool CanComplement => false;

            public override AuthenticationStage Availability => AuthenticationStage.Any;

            public override event EventHandler<EventArgs>? StateChanged;

            public override event EventHandler<CredentialsProvidedEventArgs>? CredentialsProvided;

            public void Provide(IKeyUsage key)
            {
                CredentialsProvided?.Invoke(this, new(key, null));
            }

            public override Task RevokeAsync(string? id, CancellationToken cancellationToken = default)
            {
                RevokeCount++;
                return Task.CompletedTask;
            }

            public override Task<IResult<IKeyBytes>> EnrollAsync(string id, byte[]? data, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();

            public override Task<IResult<IKeyBytes>> AcquireAsync(string id, byte[]? data, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();

            protected override Task ProvideCredentialsAsync(CancellationToken cancellationToken)
                => Task.CompletedTask;
        }
    }
}
