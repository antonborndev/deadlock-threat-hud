var ThreatHud = ThreatHud || {};

(function (ThreatHud) {
    'use strict';

    var EXPECTED_PLAYERS = 12;

    var CONTROLS_ID = 'ThreatHudReactionControls';
    var SCOREBOARD_VISIBILITY_CLASS = 'KillsAndAbilityPointsContainer';
    var BUTTON_ICON_ID = 'ThreatHudReactionButtonIcon';

    var BUTTON_SIZE = '18px';

    var ReactionValue = ThreatHud.PlayerReactionValue;
    var ReactionVisuals = ThreatHud.ReactionVisuals;
    var UiUtils = ThreatHud.CurrentMatchUiUtils;
    var isValidPanel = UiUtils.isValidPanel;

    var BUTTONS = [
        {
            reaction: ReactionValue.dislike,
            horizontalAlign: 'left',
            id: 'ThreatHudReactionDislikeButton'
        },
        {
            reaction: ReactionValue.like,
            horizontalAlign: 'right',
            id: 'ThreatHudReactionLikeButton'
        }
    ];

    function CurrentMatchReactionOverlay(topPanel, logger) {
        this._topPanel = topPanel;
        this._log = typeof logger === 'function' ? logger : function () {};
        this._renderedPanels = [];
    }

    CurrentMatchReactionOverlay.prototype.render = function (
        players,
        onReactionRequested
    ) {
        if (typeof onReactionRequested !== 'function') {
            this._log('Reaction overlay: invalid callback');
            return false;
        }

        if (!UiUtils.validatePlayers(
            players,
            EXPECTED_PLAYERS,
            this._log,
            'Reaction overlay'
        )) {
            return false;
        }

        this.clear();

        var handledCount = 0;
        var visibleCount = 0;

        for (var index = 0; index < players.length; index += 1) {
            var player = players[index];
            var result = this._renderPlayer(player, onReactionRequested);

            if (!result.handled) {
                continue;
            }

            handledCount += 1;
            visibleCount += result.visible ? 1 : 0;
            this._rememberPanel(player.panel);
        }

        this._log(
            'Reaction overlay: render complete' +
                ' | handled=' + handledCount + '/' + players.length +
                ' | visible=' + visibleCount
        );

        return handledCount === players.length;
    };

    CurrentMatchReactionOverlay.prototype.clear = function () {
        var hiddenCount = 0;

        for (var index = 0; index < this._renderedPanels.length; index += 1) {
            if (this._hideControls(this._renderedPanels[index])) {
                hiddenCount += 1;
            }
        }

        this._renderedPanels = [];

        if (hiddenCount > 0) {
            this._log('Reaction overlay: CLEAR | hidden=' + hiddenCount);
        }

        return hiddenCount;
    };

    CurrentMatchReactionOverlay.prototype.updateReaction = function (
        player,
        reaction
    ) {
        if (
            !UiUtils.isBindingCurrent(player, this._log, 'Reaction overlay') ||
            !ReactionValue.isValid(reaction)
        ) {
            return false;
        }

        var controls = this._findControls(player.panel);

        return isValidPanel(controls) &&
            this._applyReactionState(controls, reaction);
    };

    CurrentMatchReactionOverlay.prototype.setPending = function (
        player,
        pending
    ) {
        var controls = player && this._findControls(player.panel);

        if (!isValidPanel(controls)) {
            return false;
        }

        for (var index = 0; index < BUTTONS.length; index += 1) {
            var button = controls.FindChild(BUTTONS[index].id);

            if (!isValidPanel(button)) {
                return false;
            }

            button.enabled = !pending;
            button.style.opacity = pending ? '0.45' : '1.0';
        }

        return true;
    };

    CurrentMatchReactionOverlay.prototype._renderPlayer = function (
        player,
        onReactionRequested
    ) {
        var playerPanel = player.panel;

        if (!isValidPanel(playerPanel)) {
            return this._renderResult(false, false);
        }

        this._retireLegacyControls(playerPanel);

        if (!this._isValidUInt32Key(player.accountId)) {
            this._hideControls(playerPanel);
            return this._renderResult(true, false);
        }

        if (!ReactionValue.isValid(player.reaction)) {
            this._hideControls(playerPanel);
            this._log(
                'Reaction overlay: invalid reaction' +
                    ' | rosterIndex=' + player.rosterIndex +
                    ' | reaction=' + String(player.reaction)
            );
            return this._renderResult(false, false);
        }

        var controls = this._findControls(playerPanel);

        if (!isValidPanel(controls)) {
            controls = $.CreatePanel('Panel', playerPanel, CONTROLS_ID);

            if (!isValidPanel(controls)) {
                return this._renderResult(false, false);
            }

            /*
             * Must be a sibling of PlayerDetailsContainer. A child of
             * BackgroundStrip cannot rise above the portrait's input layer.
             * The native class gates both painting and input with the scoreboard.
             */
            controls.AddClass(SCOREBOARD_VISIBILITY_CLASS);
            controls.style.ignoreParentFlow = 'true';
            controls.style.flowChildren = 'none';
            controls.style.width = '95%'; // Match the native PlayerNameNWContainer.
            controls.style.height = '20px';
            controls.style.horizontalAlign = 'center';
            controls.style.verticalAlign = 'top';
            controls.style.marginTop = '90px';
            controls.style.zIndex = '1200';
        }

        this._setRowActive(controls, false);

        for (var index = 0; index < BUTTONS.length; index += 1) {
            if (!this._buildButton(
                controls, BUTTONS[index], player, onReactionRequested
            )) {
                return this._renderResult(false, false);
            }
        }

        if (!this._applyReactionState(controls, player.reaction)) {
            return this._renderResult(false, false);
        }

        this._setRowActive(controls, true);
        return this._renderResult(true, true);
    };

    CurrentMatchReactionOverlay.prototype._buildButton = function (
        controls,
        descriptor,
        player,
        onReactionRequested
    ) {
        var button = controls.FindChild(descriptor.id);

        if (!isValidPanel(button)) {
            button = $.CreatePanel('Button', controls, descriptor.id);

            if (!isValidPanel(button)) {
                return false;
            }

            button.hittest = true;
            button.hittestchildren = false;
            button.style.width = BUTTON_SIZE;
            button.style.height = BUTTON_SIZE;
            button.style.horizontalAlign = descriptor.horizontalAlign;
            button.style.verticalAlign = 'center';
        }

        button.enabled = true;
        button.style.opacity = '1.0';

        var icon = ReactionVisuals.getOrCreateImage(
            button, BUTTON_ICON_ID, descriptor.reaction, 12
        );

        if (!isValidPanel(icon)) {
            return false;
        }

        button.SetPanelEvent('onactivate', function () {
            if (controls.enabled && button.enabled) {
                onReactionRequested(player, descriptor.reaction);
            }
        });

        return true;
    };

    CurrentMatchReactionOverlay.prototype._applyReactionState = function (
        controls,
        reaction
    ) {
        if (!ReactionValue.isValid(reaction)) {
            return false;
        }

        for (var index = 0; index < BUTTONS.length; index += 1) {
            var descriptor = BUTTONS[index];
            var button = controls.FindChild(descriptor.id);

            if (!isValidPanel(button)) {
                return false;
            }

            var icon = button.FindChild(BUTTON_ICON_ID);

            if (!ReactionVisuals.applyButtonState(
                button,
                icon,
                descriptor.reaction,
                reaction
            )) {
                return false;
            }
        }

        return true;
    };

    CurrentMatchReactionOverlay.prototype._findControls = function (playerPanel) {
        return isValidPanel(playerPanel) ? playerPanel.FindChild(CONTROLS_ID) : null;
    };

    CurrentMatchReactionOverlay.prototype._setRowActive = function (controls, active) {
        // Never assign visible=true here: the native class hides the row when the scoreboard is closed.
        controls.hittest = false;
        controls.hittestchildren = active;
        controls.enabled = active;
        controls.style.opacity = active ? '1.0' : '0';
    };

    CurrentMatchReactionOverlay.prototype._hideControls = function (playerPanel) {
        var controls = this._findControls(playerPanel);

        if (!isValidPanel(controls)) {
            return false;
        }

        var wasActive = controls.enabled;
        this._setRowActive(controls, false);
        return wasActive;
    };

    // A layout hot reload can leave the previous version's two rows in the card.
    CurrentMatchReactionOverlay.prototype._retireLegacyControls = function (playerPanel) {
        var background = playerPanel.FindChildTraverse('BackgroundStrip');
        var spectate = playerPanel.FindChildTraverse('SpectatePlayerButtonPanel');
        var oldRows = [
            isValidPanel(background) && background.FindChild(CONTROLS_ID),
            isValidPanel(spectate) && spectate.FindChild('ThreatHudReactionSpectateControls')
        ];

        for (var index = 0; index < oldRows.length; index += 1) {
            var row = oldRows[index];
            if (isValidPanel(row)) {
                this._setRowActive(row, false);
                row.visible = false;
            }
        }
    };

    CurrentMatchReactionOverlay.prototype._rememberPanel = function (panel) {
        if (
            !isValidPanel(panel) ||
            UiUtils.containsPanel(this._renderedPanels, panel)
        ) {
            return;
        }

        this._renderedPanels.push(panel);
    };

    CurrentMatchReactionOverlay.prototype._renderResult = function (
        handled,
        visible
    ) {
        return {
            handled: handled,
            visible: visible
        };
    };

    CurrentMatchReactionOverlay.prototype._isValidUInt32Key = function (value) {
        var numeric = Number(value);

        return (
            isFinite(numeric) &&
            numeric >= 1 &&
            numeric <= 4294967295 &&
            Math.floor(numeric) === numeric
        );
    };

    ThreatHud.CurrentMatchReactionOverlay = CurrentMatchReactionOverlay;

})(ThreatHud);