using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Rampastring.Tools;
using Rampastring.XNAUI.Extensions;
using Rampastring.XNAUI.Input;
using static Rampastring.XNAUI.Extensions.MathExtensions;
using static Rampastring.XNAUI.Extensions.PointExtensions;
using static Rampastring.XNAUI.Extensions.RectangleExtensions;

namespace Rampastring.XNAUI.XNAControls;

/// <summary>
/// A panel that allows scrolling over arbitrarily placed child controls that overflow the size of the panel itself.
/// </summary>
public class XNAScrollPanel : XNAPanel
{
    protected const string CORNER_TEXTURE_FILENAME = "spCornerPanel.png";
    
    protected XNAHorizontalScrollBar HorizontalScrollBar;
    protected XNAScrollBar VerticalScrollBar;
    protected XNAPanel ContentPanel;
    protected XNAPanel CornerPanel;
    
    private TimeSpan _scrollKeyTime = TimeSpan.Zero;
    private TimeSpan _timeSinceLastScroll = TimeSpan.Zero;
    private bool _isScrollingQuickly = false;

    /// <summary>
    /// Raised when the scroll panel content is scrolled.
    /// </summary>
    public event EventHandler ViewPositionChanged;
    
    #region Properties
    
    #region Configurable properties
    
    /// <summary>
    /// Whether to allow scrolling with arrow keys.
    /// </summary>
    public bool AllowKeyboardInput { get; set; } = true;

    /// <summary>
    /// Whether the panel is scrolled by the mouse wheel.
    /// Disabled with INI: AllowMouseWheelScroll=No (the wheel then always goes to the
    /// child control under the cursor). Even when enabled, the panel leaves the wheel
    /// to a drop-down under the cursor, so that drop-downs and numeric input boxes can
    /// change their value with the wheel instead of the panel consuming the event.
    /// </summary>
    public bool AllowMouseWheelScroll { get; set; } = true;

    private bool _canHandleScrollWheel = true;

    /// <summary>
    /// Gets or sets whether the scroll panel handles mouse wheel events.
    /// Set to false when a child control (like a dropdown) needs to receive wheel events.
    /// </summary>
    public bool CanHandleScrollWheel
    {
        get => _canHandleScrollWheel;
        set
        {
            if (_canHandleScrollWheel == value)
                return;

            _canHandleScrollWheel = value;
        }
    }

    private (bool X, bool Y) _allowScroll = (true, true);
    
    /// <summary>
    /// Whether to allow scrolling on X or Y axes.
    /// </summary>
    public (bool X, bool Y) AllowScroll
    {
        get => _allowScroll;
        set
        {
            if (_allowScroll == value)
                return;
            
            _allowScroll = value;
            RecalculateScrollbars();
        }
    }

    /// <summary>
    /// How fast this control is scrolled?
    /// </summary>
    public int ScrollStep
    {
        get => HorizontalScrollBar.ScrollStep;
        set => HorizontalScrollBar.ScrollStep 
            = VerticalScrollBar.ScrollStep 
                = value;
    }
    
    private Point _overscrollMargin;

    /// <summary>
    /// How much can the content be "overscrolled", used for the purposes of inner panel size calculation.
    /// </summary>
    public Point OverscrollMargin
    {
        get => _overscrollMargin;
        set
        {
            value = new(Math.Max(0, value.X), Math.Max(0, value.Y));
            
            if (_overscrollMargin == value)
                return;
            
            ContentSize = ContentSize.Add(value).Subtract(_overscrollMargin);
            _overscrollMargin = value;
        }
    }
    
    private bool _drawBorders;

    public override bool DrawBorders
    {
        get => _drawBorders;
        set
        {
            if (_drawBorders == value)
                return;
            
            _drawBorders = value;
            RecalculateScrollbars();
        }
    }

    private bool _includeHiddenChildrenInContentSize = true;

    /// <summary>
    /// Determines whether children with <see cref="DrawableGameComponent.Visible"/> set to
    /// false are taken into account when calculating the size of the scroll panel's content.
    /// </summary>
    public bool IncludeHiddenChildrenInContentSize
    {
        get => _includeHiddenChildrenInContentSize;
        set
        {
            if (_includeHiddenChildrenInContentSize != value)
            {
                _includeHiddenChildrenInContentSize = value;
                RecalculateContentSize();
            }
        }
    }

    #endregion
    
    /// <summary>
    /// Size of the inner panel that contains all the content.
    /// </summary>
    public Point ContentSize
    {
        get => ContentPanel.ClientRectangle.GetSize();
        private set
        {
            ContentPanel.ClientRectangle = ContentPanel.ClientRectangle.WithSize(value);
            
            HorizontalScrollBar.Length = value.X;
            VerticalScrollBar.Length = value.Y;
            
            RecalculateScrollbars();
        }
    }

    /// <summary>
    /// The bottom-most Y coordinate of the scrollable content relative to the content panel.
    /// </summary>
    /// <summary>
    /// The bottom-most Y coordinate of the scrollable content relative to the content panel.
    /// Considers all descendant controls (not just direct children), with each control's
    /// position converted into the content panel's coordinate space.
    /// </summary>
    public int ContentBottom
    {
        get
        {
            int maxBottom = 0;
            bool found = false;

            foreach (XNAControl control in GetAllDescendants(ContentPanel))
            {
                found = true;
                maxBottom = Math.Max(maxBottom, GetRelativeLocation(control).Y + control.Height);
            }

            return found ? maxBottom : 0;
        }
    }

    /// <summary>
    /// The right-most X coordinate of the scrollable content relative to the content panel.
    /// Considers all descendant controls (not just direct children), with each control's
    /// position converted into the content panel's coordinate space.
    /// </summary>
    public int ContentRight
    {
        get
        {
            int maxRight = 0;
            bool found = false;

            foreach (XNAControl control in GetAllDescendants(ContentPanel))
            {
                found = true;
                maxRight = Math.Max(maxRight, GetRelativeLocation(control).X + control.Width);
            }

            return found ? maxRight : 0;
        }
    }

    /// <summary>
    /// Returns the location of the given control relative to <see cref="ContentPanel"/>,
    /// accumulating the offsets of every intermediate parent between the control and the
    /// content panel.
    /// </summary>
    private Point GetRelativeLocation(XNAControl control)
    {
        int x = 0;
        int y = 0;
        XNAControl current = control;

        while (current != null && current != ContentPanel)
        {
            x += current.X;
            y += current.Y;
            current = current.Parent;
        }

        return new Point(x, y);
    }

    /// <summary>
    /// Recursively enumerates all descendant controls of the given control.
    /// </summary>
    private IEnumerable<XNAControl> GetAllDescendants(XNAControl control)
    {
        foreach (XNAControl child in control.Children)
        {
            yield return child;

            foreach (XNAControl descendant in GetAllDescendants(child))
                yield return descendant;
        }
    }
    
    /// <summary>
    /// The physical offset of the <see cref="ContentPanel"/>.
    /// </summary>
    protected Point CurrentContentPanelPosition
    {
        get => ContentPanel.ClientRectangle.Location;
        set
        {
            value = new Point
            {
                X = AllowScroll.X
                    ? Clamp(value.X, Math.Min(0, -(ContentSize.X - ViewSize.X)), 0)
                    : ContentPanel.X,
                Y = AllowScroll.Y
                    ? Clamp(value.Y, Math.Min(0, -(ContentSize.Y - ViewSize.Y)), 0)
                    : ContentPanel.Y,
            };

            if (value == ContentPanel.ClientRectangle.Location)
                return;

            ContentPanel.ClientRectangle = ContentPanel.ClientRectangle with { Location = value };
            ViewPositionChanged?.Invoke(this, EventArgs.Empty);
            VerticalScrollBar.RefreshButtonY(-value.Y);
            HorizontalScrollBar.RefreshButtonX(-value.X);
        }
    }
    
    /// <summary>
    /// The size of content that can be displayed by the control at once.
    /// </summary>
    public Point ViewSize => new()
        {
            X = VerticalScrollBar.Visible ? VerticalScrollBar.X : Width,
            Y = HorizontalScrollBar.Visible ? HorizontalScrollBar.Y : Height,
        };
    
    /// <summary>
    /// Location of the viewport over the <see cref="ContentPanel"/>.
    /// </summary>
    public Point CurrentViewPosition
    {
        get => new(-CurrentContentPanelPosition.X, -CurrentContentPanelPosition.Y);
        set => CurrentContentPanelPosition = new(-value.X, -value.Y);
    }

    /// <summary>
    /// The viewport area over the <see cref="ContentPanel"/>.
    /// </summary>
    public Rectangle CurrentViewRectangle => FromLocationAndSize(CurrentViewPosition, ViewSize);
    
    /// <summary>
    /// Indicates whether the control can be scrolled 
    /// </summary>
    public (bool X, bool Y) CanScroll => (
        AllowScroll.X && ViewSize.X < ContentSize.X,
        AllowScroll.Y && ViewSize.Y < ContentSize.Y);

    #endregion
    
    public XNAScrollPanel(WindowManager windowManager) : base(windowManager)
    {
        DrawMode = ControlDrawMode.UNIQUE_RENDER_TARGET;  // so controls can be clipped
        
        HorizontalScrollBar = new XNAHorizontalScrollBar(WindowManager);
        VerticalScrollBar = new XNAScrollBar(WindowManager);
        
        ContentPanel = new XNAPanel(WindowManager)
        {
            DrawBorders = false,
        };
        CornerPanel = new XNAPanel(WindowManager)
        {
            DrawBorders = false,
            Alpha = 1.0f,
        };

        NameChanged += XNAScrollPanel_NameChanged;
        
        ClientRectangleUpdated += XNAScrollPanel_ClientRectangleUpdated;

        // Subscribe to ContentPanel child events here (constructor) instead of in
        // Initialize() so that children attached to ContentPanel *before* this panel
        // gets initialized still drive RecalculateContentSize(). INItializableWindow
        // ($CC controls in lobby/window INI files, incl. ScrollPanelMods upgrades)
        // mounts child controls onto ContentPanel before calling Initialize(), so a
        // subscription done only in Initialize() would miss those attachments and
        // leave ContentSize at (0,0), making the panel unable to show scrollbars or
        // react to the mouse wheel.
        ContentPanel.ChildAdded += ContentPanel_ChildAdded;
        ContentPanel.ChildRemoved += ContentPanel_ChildRemoved;

        // Mount ContentPanel right away (without initializing it) so the control tree
        // is complete from the moment this panel exists. INItializableWindow ($CC in
        // lobby/window INI files, incl. ScrollPanelMods upgrades) attaches child
        // controls to ContentPanel before Initialize() runs; those children must be
        // reachable through the live tree so that INI layout expressions such as
        // "$Y=getBottom(chkBases) + SPACING" (which Parser resolves by walking the
        // tree from the host window) can find ContentPanel and its contents already
        // during the incremental build. ComposeControls() is idempotent and skips the
        // content panel when it is already mounted.
        AddChildWithoutInitialize(ContentPanel);
    }

    public override void Initialize()
    {
        base.Initialize();
        
        HorizontalScrollBar.Scrolled += HorizontalScrollBar_Scrolled;
        HorizontalScrollBar.MouseScrolledHorizontally += HorizontalScrollBar_MouseScrolledHorizontally;
        // additional handler for users without horizontal scroll
        HorizontalScrollBar.MouseScrolled += HorizontalScrollBar_MouseScrolled;
        
        VerticalScrollBar.Scrolled += VerticalScrollBar_Scrolled;
        VerticalScrollBar.MouseScrolled += VerticalScrollBar_MouseScrolled;
        
        CornerPanel.BackgroundTexture = AssetLoader.AssetExists(CORNER_TEXTURE_FILENAME)
            ? AssetLoader.LoadTexture(CORNER_TEXTURE_FILENAME)
            : AssetLoader.CreateTexture(Color.Black, 2, 2);
        CornerPanel.PanelBackgroundDrawMode = PanelBackgroundImageDrawMode.STRETCHED;
        
        ComposeControls();

        // Children may have been attached to ContentPanel before this control was
        // initialized (see the constructor subscription note above). Recalculate
        // once now so ContentSize and the scrollbars reflect any pre-attached
        // content, guaranteeing the panel becomes scrollable when it overflows.
        RecalculateContentSize();
    }

    protected virtual void ComposeControls()
    {
        // ContentPanel is mounted in the constructor already (see there) so that the
        // control tree - and with it INI-expression lookups from a host window - sees
        // content children before Initialize() runs. When it was pre-mounted it has
        // not been initialized yet, so initialize it here; otherwise add it normally.
        if (!Children.Contains(ContentPanel))
            AddChild(ContentPanel);
        else
            ContentPanel.Initialize(); // pre-mounted in the ctor without initializing
        AddChild(HorizontalScrollBar);
        AddChild(VerticalScrollBar);
        AddChild(CornerPanel);
    }

    public override void Kill()
    {
        ContentPanel.ChildAdded -= ContentPanel_ChildAdded;
        ContentPanel.ChildRemoved -= ContentPanel_ChildRemoved;

        // this is needed because some of the children may be removed after ChildRemoved
        // handler was removed, thus the subscription won't be removed otherwise
        foreach (var child in ContentPanel.Children)
        {
            UnsubscribeFromChildControlEvents(child);
        }

        // don't allow to dispose the cached generic texture
        if (CornerPanel.BackgroundTexture.Name == CORNER_TEXTURE_FILENAME)
            CornerPanel.BackgroundTexture = null;

        base.Kill();
    }

    protected override void ParseControlINIAttribute(IniFile iniFile, string key, string value)
    {
        switch (key)
        {
            case "AllowKeyboardInput":
                AllowKeyboardInput = Conversions.BooleanFromString(value, AllowKeyboardInput);
                return;
            case "AllowMouseWheelScroll":
                AllowMouseWheelScroll = Conversions.BooleanFromString(value, AllowMouseWheelScroll);
                return;
            case "AllowScroll":
                string[] arr = value.Split(',');
                AllowScroll = (
                    Conversions.BooleanFromString(arr[0], true),
                    Conversions.BooleanFromString(arr[1], true));
                return;
            case "AllowScrollX":
                AllowScroll = AllowScroll with { X = Conversions.BooleanFromString(value, true) };
                return;
            case "AllowScrollY":
                AllowScroll = AllowScroll with { Y = Conversions.BooleanFromString(value, true) };
                return;
            case "ScrollStep":
                ScrollStep = int.Parse(value);
                return;
            case "OverscrollMargin":
                string[] size = value.Split(',');
                OverscrollMargin = new(
                    int.Parse(size[0], CultureInfo.InvariantCulture),
                    int.Parse(size[1], CultureInfo.InvariantCulture));
                return;
            case "OverscrollMarginX":
                OverscrollMargin = OverscrollMargin with { X = int.Parse(value, CultureInfo.InvariantCulture) };
                return;
            case "OverscrollMarginY":
                OverscrollMargin = OverscrollMargin with { Y = int.Parse(value, CultureInfo.InvariantCulture) };
                return;
            case "DrawBorders":  // overtaking this one since behavior needs to be adjusted
                DrawBorders = Conversions.BooleanFromString(value, true);
                RecalculateScrollbars();
                return;
            case "Padding":  // padding is invalid for this control
                return;
            case nameof(IncludeHiddenChildrenInContentSize):
                IncludeHiddenChildrenInContentSize = Conversions.BooleanFromString(value, IncludeHiddenChildrenInContentSize);
                return;
        }

        base.ParseControlINIAttribute(iniFile, key, value);
    }

    #region Control behavior / Handlers
    
    private void XNAScrollPanel_NameChanged(object sender, EventArgs e)
    {
        HorizontalScrollBar.Name = $"{Name}_HorizontalScrollBar";
        VerticalScrollBar.Name = $"{Name}_VerticalScrollBar";
        ContentPanel.Name = $"{Name}_ContentPanel";
        CornerPanel.Name = $"{Name}_CornerPanel";
    }
    
    #region Recalculation handlers
    
    private void XNAScrollPanel_ClientRectangleUpdated(object sender, EventArgs e)
        => RecalculateScrollbars();

    private void ContentPanel_ChildAdded(object o, ControlEventArgs e)
    {
        if (e.Control.ClientRectangle != Rectangle.Empty)
            RecalculateContentSize();

        e.Control.ClientRectangleUpdated += ChildControl_ClientRectangleUpdated;
        e.Control.VisibleChanged += ChildControl_VisibleChanged;
    }

    private void ChildControl_VisibleChanged(object sender, EventArgs e) => RecalculateContentSize();

    private void ChildControl_ClientRectangleUpdated(object sender, EventArgs args) => RecalculateContentSize();

    private void ContentPanel_ChildRemoved(object o, ControlEventArgs e)
    {
        RecalculateContentSize();
        UnsubscribeFromChildControlEvents(e.Control);
    }

    private void UnsubscribeFromChildControlEvents(XNAControl child)
    {
        child.ClientRectangleUpdated -= ChildControl_ClientRectangleUpdated;
        child.VisibleChanged -= ChildControl_VisibleChanged;
    }

    #endregion

    #region Scroll handlers

    private void HorizontalScrollBar_Scrolled(object sender, EventArgs e)
        => CurrentViewPosition = CurrentViewPosition with { X = HorizontalScrollBar.ViewLeft };

    private void VerticalScrollBar_Scrolled(object sender, EventArgs e)
        => CurrentViewPosition = CurrentViewPosition with { Y = VerticalScrollBar.ViewTop };
    
    private void HorizontalScrollBar_MouseScrolledHorizontally(object sender, InputEventArgs inputEventArgs)
    {
        if (!AllowMouseWheelScroll)
            return;

        inputEventArgs.Handled = true;
        
        CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.HorizontalScrollWheelValue * ScrollStep };
    }

    private void HorizontalScrollBar_MouseScrolled(object sender, InputEventArgs inputEventArgs)
    {
        if (!AllowMouseWheelScroll)
            return;

        inputEventArgs.Handled = true;
        
        CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.ScrollWheelValue * ScrollStep };
    }

    private void VerticalScrollBar_MouseScrolled(object sender, InputEventArgs inputEventArgs)
    {
        if (!AllowMouseWheelScroll)
            return;

        inputEventArgs.Handled = true;
        
        CurrentViewPosition = CurrentViewPosition with { Y = CurrentViewPosition.Y - Cursor.ScrollWheelValue * ScrollStep };
    }

    public override void OnPreviewMouseScrolled(InputEventArgs inputEventArgs)
    {
        base.OnPreviewMouseScrolled(inputEventArgs);

        // Don't consume the wheel when wheel scrolling is disabled or when it is over a
        // drop-down, so that the drop-down (and numeric input box) receives it.
        if (!AllowMouseWheelScroll || !CanHandleScrollWheel)
            return;

        if (CursorOverlapsDropDown())
            return;

        inputEventArgs.Handled = true;

        if (!CanScroll.Y || Keyboard.IsShiftHeldDown())
            CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.ScrollWheelValue * ScrollStep };
        else
            CurrentViewPosition = CurrentViewPosition with { Y = CurrentViewPosition.Y - Cursor.ScrollWheelValue * ScrollStep };
    }

    private bool CursorOverlapsDropDown()
    {
        return CursorOverlapsDropDown(ContentPanel, Cursor);
    }

    private static bool CursorOverlapsDropDown(XNAControl control, Cursor cursor)
    {
        foreach (var child in control.Children)
        {
            // Only a drop-down that uses the wheel takes it away from the panel;
            // hidden or disabled ones must not create a wheel dead zone.
            if (child is XNADropDown dropDown &&
                dropDown.HandlesMouseWheel &&
                dropDown.Visible &&
                dropDown.Enabled &&
                dropDown.GetWindowRectangle().Contains(cursor.Location))
            {
                return true;
            }

            if (CursorOverlapsDropDown(child, cursor))
                return true;
        }

        return false;
    }

    public override void OnPreviewMouseScrolledHorizontally(InputEventArgs inputEventArgs)
    {
        base.OnPreviewMouseScrolledHorizontally(inputEventArgs);

        if (!AllowMouseWheelScroll)
            return;

        inputEventArgs.Handled = true;

        CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.HorizontalScrollWheelValue * ScrollStep };
    }

    public override void OnMouseScrolled(InputEventArgs inputEventArgs)
    {
        // The drop-down under the cursor owns the wheel even when it cannot use it
        // (e.g. the first / last item is selected), so the panel must not scroll.
        if (!AllowMouseWheelScroll || CursorOverlapsDropDown())
        {
            base.OnMouseScrolled(inputEventArgs);
            return;
        }

        inputEventArgs.Handled = true;
        
        // scroll horizontally if no vertical scroll needed to ease the life of users without horizontal scroll
        // or if shift is held
        if (!CanScroll.Y || Keyboard.IsShiftHeldDown())
            CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.ScrollWheelValue * ScrollStep };
        else
            CurrentViewPosition = CurrentViewPosition with { Y = CurrentViewPosition.Y - Cursor.ScrollWheelValue * ScrollStep };
        
        base.OnMouseScrolled(inputEventArgs);
    }
    
    public override void OnMouseScrolledHorizontally(InputEventArgs inputEventArgs)
    {
        if (!AllowMouseWheelScroll)
        {
            base.OnMouseScrolledHorizontally(inputEventArgs);
            return;
        }

        inputEventArgs.Handled = true;
        
        CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - Cursor.HorizontalScrollWheelValue * ScrollStep };
        
        base.OnMouseScrolledHorizontally(inputEventArgs);
    }

    #endregion
    
    public override void Update(GameTime gameTime)
    {
        // A focused text box (including the inline input box of a drop-down) owns the
        // arrow keys: scrolling here would also steal its keyboard focus and cancel
        // its editing (e.g. the keyboard value adjustment of an integer input box).
        if (IsActive && AllowKeyboardInput && WindowManager.SelectedControl is not XNATextBox)
        {
            bool up = Keyboard.IsKeyHeldDown(Keys.Up);
            bool down = Keyboard.IsKeyHeldDown(Keys.Down);
            bool left = Keyboard.IsKeyHeldDown(Keys.Left);
            bool right = Keyboard.IsKeyHeldDown(Keys.Right);
            
            bool scrollingHorizontally = left != right;
            bool scrollingVertically = up != down;
            bool anyValidInput = scrollingHorizontally || scrollingVertically;
            
            if (scrollingVertically)
                HandleScrollKeyDown(gameTime, up ? ScrollUp : ScrollDown);
            
            if (scrollingHorizontally)
                HandleScrollKeyDown(gameTime, left ? ScrollLeft : ScrollRight);

            if (!anyValidInput)
            {
                _isScrollingQuickly = false;
                _timeSinceLastScroll = TimeSpan.Zero;
                _scrollKeyTime = TimeSpan.Zero;
            }
        }

        base.Update(gameTime);
    }

    protected virtual void HandleScrollKeyDown(GameTime gameTime, Action action)
    {
        if (_scrollKeyTime.Equals(TimeSpan.Zero))
            action();

        WindowManager.SelectedControl = this;

        _scrollKeyTime += gameTime.ElapsedGameTime;

        if (_isScrollingQuickly)
        {
            _timeSinceLastScroll += gameTime.ElapsedGameTime;

            if (_timeSinceLastScroll > TimeSpan.FromSeconds(XNAUIConstants.KEYBOARD_SCROLL_REPEAT_TIME))
            {
                _timeSinceLastScroll = TimeSpan.Zero;
                action();
            }
        }

        if (_scrollKeyTime > TimeSpan.FromSeconds(XNAUIConstants.KEYBOARD_FAST_SCROLL_TRIGGER_TIME) && !_isScrollingQuickly)
        {
            _isScrollingQuickly = true;
            _timeSinceLastScroll = TimeSpan.Zero;
        }
    }
    
    #endregion

    #region Recalculation methods
    
    /// <summary>
    /// Readjusts the inner panel size using coords of its children.
    /// </summary>
    protected virtual void RecalculateContentSize()
    {
        // TODO profile and perhaps optimize this via sorted array of max control sizes
        Point contentSize = ContentPanel.Children
            .Where(c => IncludeHiddenChildrenInContentSize ? true : c.Visible)
            .Select(c => new Point(c.Right, c.Bottom))
            .Aggregate(Point.Zero, (accumulated, next) 
                => new Point(Math.Max(accumulated.X, next.X), Math.Max(accumulated.Y, next.Y)));

        ContentSize = contentSize.Add(OverscrollMargin);
    }

    /// <summary>
    /// Readjusts the scrollbar sizes, max values etc.
    /// </summary>
    protected virtual void RecalculateScrollbars()
    {
        if (Width == 0 || Height == 0)
            return;
        
        int border = DrawBorders ? 1 : 0;
        int border2x = border * 2;

        #region Visibility calculations

        Point viewSizeNoScrollbars = ClientRectangle.GetSize();
        Point viewSizeWithScrollbars = new()
        {
            X = Width - VerticalScrollBar.ScrollWidth - border,
            Y = Height - HorizontalScrollBar.ScrollHeight - border,
        };

        // soft means only overflows if the scrollbar-bound area is overflown
        (bool X, bool Y) isOverflowingSoft = new()
        {
            X = ContentSize.X > viewSizeWithScrollbars.X,
            Y = ContentSize.Y > viewSizeWithScrollbars.Y,
        };
        
        // hard means whole control area (when scrollbars are hidden) is overflown
        (bool X, bool Y) isOverflowingHard = new()
        {
            X = ContentSize.X > viewSizeNoScrollbars.X,
            Y = ContentSize.Y > viewSizeNoScrollbars.Y,
        };

        // X means the need for vertical scrollbar, Y - horizontal
        // this complexity here handles the cases when addition of
        // a scrollbar makes another coord overflow
        (bool X, bool Y) scrollbarVisible = new()
        {
            X = AllowScroll.X && (isOverflowingHard.X || isOverflowingSoft.X && isOverflowingHard.Y),
            Y = AllowScroll.Y && (isOverflowingHard.Y || isOverflowingSoft.Y && isOverflowingHard.X),
        };
        
        (HorizontalScrollBar.Visible, VerticalScrollBar.Visible) = scrollbarVisible;
        CornerPanel.Visible = scrollbarVisible.X && scrollbarVisible.Y;

        #endregion
        
        HorizontalScrollBar.ClientRectangle = new()
        {
            X = border,
            Y = Height - HorizontalScrollBar.ScrollHeight - border,
            Width = Width - border2x - (scrollbarVisible.Y ? VerticalScrollBar.ScrollWidth : 0),
            Height = HorizontalScrollBar.ScrollHeight,
        };

        VerticalScrollBar.ClientRectangle = new()
        {
            X = Width - VerticalScrollBar.ScrollWidth - border,
            Y = border,
            Width = VerticalScrollBar.ScrollWidth,
            Height = Height - border2x - (scrollbarVisible.X ? HorizontalScrollBar.ScrollHeight : 0),
        };

        // keep in mind that CurrentViewSize call here relies on correct placement of scrollbars
        CornerPanel.ClientRectangle = FromLocationAndSize(ViewSize,
            ClientRectangle.GetSize().Subtract(ViewSize).Subtract(FromInt(border))
        );
        
        HorizontalScrollBar.DisplayedPixelCount = ViewSize.X;
        VerticalScrollBar.DisplayedPixelCount = ViewSize.Y;
        
        HorizontalScrollBar.Refresh();
        VerticalScrollBar.Refresh();

        ScrollTo(CurrentViewPosition);
    }

    /// <summary>
    /// Adds a child control to the scrollable content panel.
    /// </summary>
    public void AddContentChild(XNAControl child)
    {
        ContentPanel.AddChild(child);
    }

    /// <summary>
    /// Returns a copy of the content panel's children and removes them
    /// from the content panel.
    /// </summary>
    public List<XNAControl> ExtractContentChildren()
    {
        var children = new List<XNAControl>(ContentPanel.Children);
        foreach (var child in children)
            ContentPanel.RemoveChild(child);
        return children;
    }

    /// <summary>
    /// Returns all child controls that should be processed recursively for INI attributes.
    /// This includes controls in the ContentPanel for scroll panels.
    /// </summary>
    public IEnumerable<XNAControl> GetChildrenForINIProcessing()
    {
        // Return children directly on this panel
        foreach (var child in Children)
            yield return child;

        // Also return children in the ContentPanel
        foreach (var child in ContentPanel.Children)
            yield return child;
    }

    /// <summary>
    /// Forces recalculation of scrollbar sizes and positions.
    /// </summary>
    public void RefreshScrollbars()
    {
        RecalculateContentSize();
        RecalculateScrollbars();
    }
    
    #endregion

    #region Scroll methods

    /// <summary>
    /// Scrolls to the specified rectangle.
    /// </summary>
    /// <remarks>
    /// If the rectangle is bigger than the viewport - scrolls to its top/left bounds.
    /// </remarks>
    /// <param name="rect">The rectangle (in local coordinates) to scroll to.</param>
    public virtual void ScrollTo(Rectangle rect)
    {
        // Currently the calculations below make the viewport shift the minimal amount needed to
        // fully show the rectangle we're scrolling to.
        
        // Math.Min calls inside the calculation are responsible for handling controls bigger
        // than the viewport (basically makes the viewport snap to top left corner, or top/left
        // sides separately if it overflows on only one side).
        
        // As an alternative implementation you might want to have the viewport scroll to
        // the closest part of the control. To do that - remove the aforementioned Math.Min
        // calls and simply flip min and max values (or flip places of CurrentViewRectangle
        // and rect in the calculation) on the axes where the rect is bigger than CurrentViewRectangle.
        
        // Another implementation to consider here is that when the rectangle to scroll to could be centered
        // within the viewport. This is a more niche implementation though, and it could be argued that
        // it would be better if the descendants of this control implement it instead for their specific
        // use cases.
        
        CurrentViewPosition = new()
        {
            X = Clamp(value: CurrentViewRectangle.X,
                min: Math.Min(rect.X + rect.Width - CurrentViewRectangle.Width, rect.X),
                max: rect.X),
            Y = Clamp(value: CurrentViewRectangle.Y,
                min: Math.Min(rect.Y + rect.Height - CurrentViewRectangle.Height, rect.Y),
                max: rect.Y),
        };
    }

    /// <summary>
    /// Scrolls to the specified point.
    /// </summary>
    /// <param name="point">The point (in local coordinates) to scroll to.</param>
    public void ScrollTo(Point point) => ScrollTo(rect: FromLocationAndSize(point, Point.Zero));
    
    /// <summary>
    /// Scrolls to the specified child control.
    /// </summary>
    /// <param name="control">The child control of <see cref="ContentPanel"/> to scroll to.</param>
    public void ScrollToChildControl(XNAControl control) => ScrollTo(control.ClientRectangle);
    
    private void ScrollUp() => CurrentViewPosition = CurrentViewPosition with { Y = CurrentViewPosition.Y - ScrollStep };

    private void ScrollDown() => CurrentViewPosition = CurrentViewPosition with { Y = CurrentViewPosition.Y + ScrollStep };

    private void ScrollLeft() => CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X - ScrollStep };

    private void ScrollRight() => CurrentViewPosition = CurrentViewPosition with { X = CurrentViewPosition.X + ScrollStep };
    
    public void ScrollToTop() => CurrentViewPosition = CurrentViewPosition with { Y = 0 };

    public void ScrollToBottom() => CurrentViewPosition = CurrentViewPosition with { Y = ContentSize.Y - ViewSize.Y };

    public void ScrollToLeft() => CurrentViewPosition = CurrentViewPosition with { X = 0 };

    public void ScrollToRight() => CurrentViewPosition = CurrentViewPosition with { X = ContentSize.X - ViewSize.X };

    public void ScrollToBegin()
    {
        ScrollToTop();
        ScrollToLeft();
    }
    
    public void ScrollToEnd()
    {
        ScrollToBottom();
        ScrollToRight();
    }
    
    #endregion
}
