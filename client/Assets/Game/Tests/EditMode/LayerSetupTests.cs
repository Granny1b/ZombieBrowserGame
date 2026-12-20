using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The physics layers and the collision matrix in ProjectSettings (ADR 004): if a settings change brought hard
    /// Player x Player collision back, every touch between players would mispredict again (up to 0.8 m corrections).
    /// </summary>
    public sealed class LayerSetupTests
    {
        [TestCase(GameLayers.Level, GameLayers.LevelName)]
        [TestCase(GameLayers.Player, GameLayers.PlayerName)]
        [TestCase(GameLayers.Zombie, GameLayers.ZombieName)]
        [TestCase(GameLayers.Glass, GameLayers.GlassName)]
        public void Layer_HasOurName(int layer, string name)
        {
            Assert.That(LayerMask.LayerToName(layer), Is.EqualTo(name));
            Assert.That(LayerMask.NameToLayer(name), Is.EqualTo(layer));
        }

        [Test]
        public void PlayersDoNotCollideWithEachOther()
        {
            Assert.That(Physics.GetIgnoreLayerCollision(GameLayers.Player, GameLayers.Player), Is.True);
        }

        [Test]
        public void PlayersDoNotCollideWithGlass()
        {
            // ADR 024 W1: a pane that breaks must never change how a player moves, or the owner would mispredict.
            Assert.That(Physics.GetIgnoreLayerCollision(GameLayers.Player, GameLayers.Glass), Is.True);
        }

        [Test]
        public void EveryOtherLayerPairStillCollides()
        {
            // Only Player x Player and Player x Glass are off; players still collide with the level (and Default).
            for (var a = 0; a < 32; a++)
            {
                for (var b = a; b < 32; b++)
                {
                    var expectIgnored = a == GameLayers.Player && (b == GameLayers.Player || b == GameLayers.Glass);
                    Assert.That(Physics.GetIgnoreLayerCollision(a, b), Is.EqualTo(expectIgnored), $"layers {a} x {b}");
                }
            }
        }

        [Test]
        public void LevelMask_SeesLevelAndDefault_NotPlayersOrZombies()
        {
            Assert.That(GameLayers.LevelMask & (1 << GameLayers.Level), Is.Not.Zero);
            Assert.That(GameLayers.LevelMask & (1 << GameLayers.Default), Is.Not.Zero, "transition: Default still counts");
            Assert.That(GameLayers.LevelMask & GameLayers.PlayerMask, Is.Zero);
            Assert.That(GameLayers.LevelMask & GameLayers.ZombieMask, Is.Zero);
            Assert.That(GameLayers.LevelMask & GameLayers.GlassMask, Is.Zero, "movement, the camera and shots never see glass");
        }

        [Test]
        public void SightMask_IsTheLevelAndGlass()
        {
            Assert.That(GameLayers.SightMask, Is.EqualTo(GameLayers.LevelMask | (1 << GameLayers.Glass)));
        }
    }
}
