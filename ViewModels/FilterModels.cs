using System;
using CommunityToolkit.Mvvm.ComponentModel;
using ShotVault.Models;

namespace ShotVault.ViewModels
{
    /// <summary>A game entry in the sidebar filter list.</summary>
    public class GameFilter
    {
        public string Name { get; }
        public int Count { get; }
        public bool IsAll { get; set; }

        /// <summary>True for user-created categories (added via "+" or by moving a card into a new
        /// name). Only these can be deleted - auto-detected game names cannot.</summary>
        public bool IsCustom { get; }

        public GameFilter(string name, int count, bool isCustom = false)
        {
            Name = name;
            Count = count;
            IsCustom = isCustom;
        }

        public string Label => $"{Name}  ({Count})";
    }

    /// <summary>A toggleable, renamable source in the sidebar.</summary>
    public partial class SourceToggle : ObservableObject
    {
        private readonly Action<SourceToggle> _onToggle;
        private readonly Action<SourceToggle> _onRename;

        public MediaSourceDefinition Def { get; }

        [ObservableProperty]
        private bool _enabled;

        [ObservableProperty]
        private string _name;

        public SourceToggle(MediaSourceDefinition def, Action<SourceToggle> onToggle, Action<SourceToggle> onRename)
        {
            Def = def;
            _onToggle = onToggle;
            _onRename = onRename;
            _enabled = def.Enabled; // set fields directly so callbacks do not fire on load
            _name = def.DisplayName;
        }

        public string DisplayName => Def.DisplayName;
        public string FolderPath => Def.FolderPath;

        /// <summary>Default platform sources (non-custom) cannot be renamed or deleted.</summary>
        public bool IsProtected => Def.Kind != SourceKind.Custom;

        partial void OnEnabledChanged(bool value)
        {
            Def.Enabled = value;
            _onToggle(this);
        }

        partial void OnNameChanged(string value)
        {
            var trimmed = string.IsNullOrWhiteSpace(value) ? Def.DisplayName : value.Trim();
            Def.DisplayName = trimmed;
            _onRename(this);
        }
    }
}
