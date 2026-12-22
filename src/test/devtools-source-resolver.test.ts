import { test } from 'node:test';
import * as assert from 'node:assert';
import * as path from 'node:path';
import {
    authoredUnavailableNote,
    enclosingDataTemplate,
    stripSourceScheme,
    isAbsoluteLocalPath,
    sourceCandidates,
    toZeroBasedPosition,
} from '../devtools/source-resolver';

test('strips the packaged app scheme', () => {
    assert.strictEqual(stripSourceScheme('ms-appx:///MainWindow.xaml'), 'MainWindow.xaml');
    assert.strictEqual(stripSourceScheme('ms-appx-web:///Views/Page.xaml'), 'Views/Page.xaml');
});

test('scheme stripping is case-insensitive and trims whitespace', () => {
    assert.strictEqual(stripSourceScheme('  MS-APPX:///MainWindow.xaml  '), 'MainWindow.xaml');
});

test('leaves plain paths untouched', () => {
    assert.strictEqual(stripSourceScheme('C:\\src\\MainWindow.xaml'), 'C:\\src\\MainWindow.xaml');
    assert.strictEqual(stripSourceScheme('Views/Page.xaml'), 'Views/Page.xaml');
});

test('recognizes absolute local paths', () => {
    assert.strictEqual(isAbsoluteLocalPath('C:\\src\\App.xaml'), true);
    assert.strictEqual(isAbsoluteLocalPath('c:/src/App.xaml'), true);
    assert.strictEqual(isAbsoluteLocalPath('\\\\server\\share\\App.xaml'), true);
    assert.strictEqual(isAbsoluteLocalPath('Views/Page.xaml'), false);
    assert.strictEqual(isAbsoluteLocalPath('ms-appx:///App.xaml'), false);
});

test('offers the relative path then the bare file name', () => {
    // Packaging sometimes flattens nested XAML, so the base name is a required
    // fallback rather than a nicety.
    assert.deepStrictEqual(
        sourceCandidates('ms-appx:///Views/Page.xaml'),
        [path.join('Views', 'Page.xaml'), 'Page.xaml'],
    );
});

test('does not duplicate a candidate for a top-level file', () => {
    assert.deepStrictEqual(sourceCandidates('ms-appx:///MainWindow.xaml'), ['MainWindow.xaml']);
});

test('returns nothing for an empty reference', () => {
    assert.deepStrictEqual(sourceCandidates('ms-appx:///'), []);
    assert.deepStrictEqual(sourceCandidates('   '), []);
});

test('converts 1-based protocol positions to 0-based', () => {
    assert.deepStrictEqual(toZeroBasedPosition(12, 5), { line: 11, column: 4 });
});

test('collapses missing or zero positions to the file start', () => {
    assert.deepStrictEqual(toZeroBasedPosition(undefined, undefined), { line: 0, column: 0 });
    assert.deepStrictEqual(toZeroBasedPosition(0, 0), { line: 0, column: 0 });
    assert.deepStrictEqual(toZeroBasedPosition(-3, -1), { line: 0, column: 0 });
});

test('an element whose authored values can\'t be shown says why, as the native window does', () => {
    assert.equal(authoredUnavailableNote('available', 'MainPage.xaml', true), undefined);
    assert.equal(authoredUnavailableNote('csharp', 'App.cs', true), undefined);
    assert.match(authoredUnavailableNote('stale', 'MainPage.xaml', true) ?? '', /changed after the app was built/);
    assert.match(authoredUnavailableNote('noFile', 'MainPage.xaml', true) ?? '', /couldn't be opened/);
    assert.match(authoredUnavailableNote('noSourceInfo', undefined, false) ?? '', /isn't available in this app/);
    assert.match(authoredUnavailableNote('noSourceInfo', undefined, true) ?? '', /no XAML source location for this element/,
        'when other elements report a source, the build and launch are not blamed');
    assert.match(authoredUnavailableNote('noSourceInfo', 'ms-appx:///Microsoft.UI.Xaml/Themes/generic.xaml', true) ?? '',
        /^generic\.xaml is framework XAML/);
    assert.doesNotMatch(authoredUnavailableNote('noSourceInfo', 'C:\\MyApp\\Themes\\Generic.xaml', true) ?? '', /framework XAML/,
        "an app's own control templates are not WinUI's");
});

test('an element inside an ItemTemplate is found to come from a DataTemplate; one beside it is not', () => {
    const xaml = [
        '<StackPanel>',                                              // 1
        '    <!-- <DataTemplate> in a comment does not count -->',   // 2
        '    <TextBlock Text="a > b" />',                            // 3
        '    <ItemsControl>',                                        // 4
        '        <ItemsControl.ItemTemplate>',                       // 5
        '            <DataTemplate x:DataType="x:String">',          // 6
        '                <TextBlock Text="{Binding}" />',            // 7
        '            </DataTemplate>',                               // 8
        '        </ItemsControl.ItemTemplate>',                      // 9
        '    </ItemsControl>',                                       // 10
        '    <Button />',                                            // 11
        '</StackPanel>',                                             // 12
    ].join('\r\n');
    assert.strictEqual(enclosingDataTemplate(xaml, 7, 17), 'DataTemplate');
    assert.strictEqual(enclosingDataTemplate(xaml, 3, 5), undefined);
    assert.strictEqual(enclosingDataTemplate(xaml, 11, 5), undefined);
    assert.strictEqual(enclosingDataTemplate(xaml, 40), undefined);
});
