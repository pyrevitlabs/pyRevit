using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using PyRevitLabs.PyRevit.Forms.Binding;
using Python.Runtime;
using Xunit;

namespace PyRevitLabs.PyRevit.Forms.Binding.Tests;

/// <summary>Plain Python data behaves in real WPF under pythonnet as it does under IronPython.</summary>
[Collection(PythonWpfCollection.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class PythonBindingTests(PythonWpfHost host) {
    private const string Common = @"
import clr
import System
from collections import namedtuple
from System.Windows import Controls, Data, Markup, Window, WindowStartupLocation
from System.ComponentModel import ListSortDirection, SortDescription


class Item(object):
    __hash__ = None

    def __init__(self, name, count, active=True):
        self.name = name
        self.count = count
        self.active = active

    def __eq__(self, other):
        raise AssertionError('WPF must not use Python equality')


def read(model, path):
    text = Controls.TextBlock()
    text.DataContext = model
    text.SetBinding(Controls.TextBlock.TextProperty, Data.Binding(path)).UpdateTarget()
    return text.Text


def shown(content):
    window = Window()
    window.ShowActivated = False
    window.WindowStartupLocation = WindowStartupLocation.Manual
    window.Left = -20000
    window.Content = content
    window.Show()
    window.UpdateLayout()
    return window
";

    private void Python(string code) {
        host.Exec(Common + code);
    }

    /// <summary>Registering the codecs after a first conversion still changes how that object converts, and lists start passing as <c>IEnumerable</c>.</summary>
    [Fact]
    public void CodecsRegisteredLateReplaceCachedConversions() {
        Assert.True(host.EarlyListFailed);
        Assert.IsType<PythonObjectProxy>(host.EarlyHolderItem);
    }

    /// <summary>Python ints passed as <c>object</c> become <c>Int32</c> or <c>Int64</c> by size; bools stay <c>Boolean</c>.</summary>
    [Fact]
    public void IntsPassedAsObjectsBecomeClrIntegers() {
        host.Run(() => {
            ArrayList holder;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "holder = System.Collections.ArrayList()\nfor value in (5, 2 ** 40, 2 ** 80, True, -2 ** 63, 2 ** 63 - 1, -2 ** 63 - 1, 2 ** 63):\n    holder.Add(value)\nassert holder[0] == 5 and holder[2] == 2 ** 80\n");
                holder = (ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!;
            }
            Assert.IsType<int>(holder[0]);
            Assert.IsType<long>(holder[1]);
            Assert.IsNotType<long>(holder[2]);
            Assert.IsType<bool>(holder[3]);
            Assert.Equal(long.MinValue, Assert.IsType<long>(holder[4]));
            Assert.Equal(long.MaxValue, Assert.IsType<long>(holder[5]));
            Assert.IsNotType<long>(holder[6]);
            Assert.IsNotType<long>(holder[7]);
        });
        Python(@"
class Model(object):
    def __init__(self):
        self.level = 2
        self.levels = [Item('L1', 1), Item('L2', 2)]

combo = Controls.ComboBox()
combo.DisplayMemberPath = 'name'
combo.SelectedValuePath = 'count'
combo.SetBinding(Controls.ItemsControl.ItemsSourceProperty, Data.Binding('levels'))
binding = Data.Binding('level')
binding.Mode = Data.BindingMode.TwoWay
combo.SetBinding(Controls.Primitives.Selector.SelectedValueProperty, binding)
model = Model()
combo.DataContext = model
window = shown(combo)
try:
    assert combo.SelectedIndex == 1
    combo.SelectedIndex = 0
    assert model.level == 1 and type(model.level) is int
finally:
    window.Close()
");
    }

    /// <summary>A mapping given as <c>ItemsSource</c> lists its keys, including integer keys.</summary>
    [Fact]
    public void MappingSourceListsItsKeys() {
        Python(@"
from collections import UserDict
for mapping, keys in ((UserDict({'A': 1}), ['A']), (UserDict({0: 'x', 5: 'y'}), [0, 5])):
    box = Controls.ListBox()
    box.ItemsSource = mapping
    assert [item for item in box.Items] == keys, [item for item in box.Items]
");
    }

    /// <summary>A list given as <c>ItemsSource</c> reads back as the same list, and <c>Items.Refresh</c> sees later edits.</summary>
    [Fact]
    public void ListSourceIsLiveAndReadsBackAsTheSamePythonList() {
        Python(@"
items = [Item('a', 1), Item('b', 2)]
box = Controls.ListBox()
box.ItemsSource = items
assert box.ItemsSource is items
assert box.Items.Count == 2
items.append(Item('c', 3))
box.Items.Refresh()
assert box.Items.Count == 3
assert box.Items[2] is items[2]
del items[0]
box.Items.Refresh()
assert box.Items.Count == 2 and box.Items[0] is items[0]
assert box.ItemsSource.index(items[0]) == 0
");
    }

    /// <summary>Selections and selection events hand back the original Python objects.</summary>
    [Fact]
    public void ItemsGoBackToPythonAsTheOriginalObjects() {
        Python(@"
items = [Item('a', 1), Item('b', 2), Item('c', 3)]
box = Controls.ListBox()
added = []
box.SelectionChanged += lambda sender, args: added.extend(args.AddedItems)
box.ItemsSource = items
window = shown(box)
try:
    box.SelectedIndex = 1
    assert box.SelectedItem is items[1]
    assert added[0] is items[1]
    assert box.Items[2] is items[2]
    assert all(a is b for a, b in zip(box.Items, items))
    container = box.ItemContainerGenerator.ContainerFromItem(items[2])
    assert container is not None
    assert container.DataContext is items[2]
    box.SelectedItem = items[0]
    assert box.SelectedIndex == 0
finally:
    window.Close()

tagged = Controls.TextBlock()
tagged.Tag = items[0]
assert tagged.Tag is items[0]
tagged.DataContext = items[1]
assert tagged.DataContext is items[1]
");
    }

    /// <summary>Bindings read Python attributes as CLR values, including nested paths.</summary>
    [Fact]
    public void AttributesConvertToClrValuesForBindings() {
        Python(@"
class Child(object):
    def __init__(self):
        self.label = 'child'

class Model(object):
    def __init__(self):
        self.flag = True
        self.count = 7
        self.big = 2 ** 40
        self.ratio = 0.5
        self.text = 'hello'
        self.nothing = None
        self.child = Child()
        self.values = ['x', 'y']

    @property
    def computed(self):
        return self.count * 2

    def __getattr__(self, name):
        if name == 'dynamic':
            return 'from getattr'
        raise AttributeError(name)

model = Model()
assert read(model, 'text') == 'hello'
assert read(model, 'count') == '7'
assert read(model, 'computed') == '14'
assert read(model, 'child.label') == 'child'
assert read(model, 'values[1]') == 'y'
assert read(model, 'values.Count') == '2'
assert read(model, 'dynamic') == 'from getattr'
model.text = 'changed'
assert read(model, 'text') == 'changed'

Point = namedtuple('Point', 'x y')
assert read(Point(3, 4), 'y') == '4'
");
        host.Run(() => {
            object proxy;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "class Model(object):\n    def __init__(self):\n        self.flag = True\n        self.count = 7\n        self.big = 2 ** 40\n        self.ratio = 0.5\n        self.text = 'hello'\n        self.nothing = None\n        self.values = [1]\nholder = System.Collections.ArrayList()\nholder.Add(Model())\n");
                proxy = ((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
            }
            var properties = TypeDescriptor.GetProperties(proxy);
            Assert.Equal(true, properties["flag"]!.GetValue(proxy));
            Assert.Equal(7, properties["count"]!.GetValue(proxy));
            Assert.Equal(1L << 40, properties["big"]!.GetValue(proxy));
            Assert.Equal(0.5, properties["ratio"]!.GetValue(proxy));
            Assert.Equal("hello", properties["text"]!.GetValue(proxy));
            Assert.Null(properties["nothing"]!.GetValue(proxy));
            Assert.IsType<PythonListProxy>(properties["values"]!.GetValue(proxy));
            Assert.Null(properties["missing"]);
        });
    }

    /// <summary>Two-way bindings write edits back to Python attributes and properties.</summary>
    [Fact]
    public void TwoWayBindingsWriteBackToPython() {
        Python(@"
class Model(object):
    def __init__(self):
        self.name = 'before'
        self.flag = False
        self._size = 1

    @property
    def size(self):
        return self._size

    @size.setter
    def size(self, value):
        self._size = int(value)

model = Model()
editor = Controls.TextBox()
editor.DataContext = model
expression = editor.SetBinding(Controls.TextBox.TextProperty, Data.Binding('name'))
expression.UpdateTarget()
assert editor.Text == 'before'
editor.Text = 'after'
expression.UpdateSource()
assert model.name == 'after'

check = Controls.CheckBox()
check.DataContext = model
binding = Data.Binding('flag')
binding.Mode = Data.BindingMode.TwoWay
check.SetBinding(Controls.CheckBox.IsCheckedProperty, binding)
check.IsChecked = True
assert model.flag is True

sizer = Controls.TextBox()
sizer.DataContext = model
sized = sizer.SetBinding(Controls.TextBox.TextProperty, Data.Binding('size'))
sizer.Text = '5'
sized.UpdateSource()
assert model.size == 5

mirror = Controls.TextBlock()
mirror.DataContext = model
mirror.SetBinding(Controls.TextBlock.TextProperty, Data.Binding('name'))
editor.Text = 'synced'
expression.UpdateSource()
assert mirror.Text == 'synced'
");
    }

    /// <summary>Writes through a proxy raise <c>PropertyChanged</c>, so WPF listens weakly instead of through shared descriptors.</summary>
    [Fact]
    public void ProxyWritesRaisePropertyChanged() {
        host.Run(() => {
            object proxy;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "holder = System.Collections.ArrayList()\nholder.Add(Item('a', 1))\n");
                proxy = ((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
            }
            var notifier = Assert.IsAssignableFrom<INotifyPropertyChanged>(proxy);
            var changed = new List<string?>();
            notifier.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            TypeDescriptor.GetProperties(proxy)["name"]!.SetValue(proxy, "b");
            Assert.Equal(new string?[] { "name" }, changed);
            Assert.Equal("b", TypeDescriptor.GetProperties(proxy)["name"]!.GetValue(proxy));
        });
    }

    /// <summary>Data triggers compare against converted values as under IronPython.</summary>
    [Fact]
    public void DataTriggersCompareConvertedValues() {
        Python(@"
markup = '''
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <Border.Style>
    <Style TargetType='Border'>
      <Setter Property='Tag' Value='none'/>
      <Style.Triggers>
        <DataTrigger Binding='{Binding active}' Value='True'><Setter Property='Tag' Value='active'/></DataTrigger>
        <DataTrigger Binding='{Binding name}' Value='special'><Setter Property='Tag' Value='special'/></DataTrigger>
        <DataTrigger Binding='{Binding count}' Value='3'><Setter Property='Tag' Value='three'/></DataTrigger>
      </Style.Triggers>
    </Style>
  </Border.Style>
</Border>'''
cases = [(Item('a', 1, True), 'active'), (Item('special', 1, False), 'special'),
         (Item('b', 3, False), 'three'), (Item('c', 1, False), 'none')]
for item, expected in cases:
    border = Markup.XamlReader.Parse(markup)
    border.DataContext = item
    window = shown(border)
    try:
        assert str(border.Tag) == expected, (item.name, border.Tag)
    finally:
        window.Close()
");
    }

    /// <summary>Sorting, filtering, <c>DisplayMemberPath</c> and <c>SelectedValuePath</c> read the proxied attribute values.</summary>
    [Fact]
    public void SortingFilteringAndPathsUseProxiedValues() {
        Python(@"
items = [Item('c', 3), Item('a', 1), Item('b', 2)]
box = Controls.ListBox()
box.ItemsSource = items
box.DisplayMemberPath = 'name'
box.SelectedValuePath = 'count'
box.Items.SortDescriptions.Add(SortDescription('count', ListSortDirection.Ascending))
assert [item.name for item in box.Items] == ['a', 'b', 'c']
assert box.Items[0] is items[1]

seen = []
def keep(item):
    seen.append(item)
    return item.count > 1
box.Items.Filter = System.Predicate[System.Object](keep)
assert box.Items.Count == 2
assert all(any(item is original for original in items) for item in seen)

window = shown(box)
try:
    box.SelectedIndex = 0
    assert box.SelectedValue == 2
    assert box.SelectedItem is items[2]
finally:
    window.Close()

grid = Controls.DataGrid()
grid.AutoGenerateColumns = True
grid.ItemsSource = [Item('a', 1)]
window = shown(grid)
try:
    headers = [str(column.Header) for column in grid.Columns]
    assert headers == ['name', 'count', 'active'], headers
finally:
    window.Close()
");
    }

    /// <summary>Dict items can be selected and bind their keys as properties.</summary>
    [Fact]
    public void DictItemsAreSelectableAndBindTheirKeys() {
        Python(@"
items = [{'name': 'first'}, {'name': 'second'}]
box = Controls.ListBox()
box.ItemsSource = items
box.DisplayMemberPath = 'name'
window = shown(box)
try:
    box.SelectedIndex = 1
    assert box.SelectedItem is items[1]
    box.SelectedIndex = 0
    assert box.SelectedItem is items[0]
finally:
    window.Close()

wrapper = Item('wrapper', 0)
wrapper.records = items
editor = Controls.TextBox()
editor.DataContext = wrapper
editor.SetBinding(Controls.TextBox.TextProperty, Data.Binding('records[1].name'))
expression = editor.GetBindingExpression(Controls.TextBox.TextProperty)
expression.UpdateTarget()
assert editor.Text == 'second'
editor.Text = 'edited'
expression.UpdateSource()
assert items[1]['name'] == 'edited'
");
    }

    private const string BagHelpers = @"
from collections import OrderedDict, Counter, defaultdict
from PyRevitLabs.PyRevit.Forms.Binding import PythonBinding


def bag(data):
    return PythonBinding.DictSource(data)


def edit(data, path, text):
    editor = Controls.TextBox()
    editor.DataContext = bag(data)
    editor.SetBinding(Controls.TextBox.TextProperty, Data.Binding(path))
    expression = editor.GetBindingExpression(Controls.TextBox.TextProperty)
    expression.UpdateTarget()
    editor.Text = text
    expression.UpdateSource()
";

    /// <summary>A dict source binds its keys by plain name and by <c>[key]</c>, nested and in dict subclasses.</summary>
    [Fact]
    public void DictKeysReadByNameAndIndexer() {
        Python(BagHelpers + @"
data = {'a': 'alpha', 'inner': {'b': 'beta'}, 'n': 3}
assert read(bag(data), 'a') == 'alpha'
assert read(bag(data), '[a]') == 'alpha'
assert read(bag(data), '[n]') == '3'
assert read(bag(data), '[inner][b]') == 'beta'
assert read(bag(data), 'inner.b') == 'beta'
assert read(bag(OrderedDict(a='ordered')), '[a]') == 'ordered'
assert read(bag(Counter('aab')), '[a]') == '2'
");
    }

    /// <summary>A missing dict key reads as empty without an exception and is not inserted, even by a <c>defaultdict</c>.</summary>
    [Fact]
    public void MissingDictKeyReadsAsEmpty() {
        Python(BagHelpers + @"
data = {'a': 'alpha'}
assert read(bag(data), 'missing') == ''
assert read(bag(data), '[missing]') == ''
assert read(bag(data), '[missing][deeper]') == ''
missing = defaultdict(list)
assert read(bag(missing), '[x]') == ''
assert read(bag(missing), 'x') == ''
assert len(missing) == 0 and data == {'a': 'alpha'}
");
    }

    /// <summary>Overriding <c>__contains__</c>, <c>__getitem__</c> or <c>__missing__</c> neither exposes virtual keys nor inserts keys; stored keys still read.</summary>
    [Fact]
    public void DictSubclassOverridesDoNotExposeOrInsertKeys() {
        Python(BagHelpers + @"
class Claims(dict):
    def __contains__(self, key):
        return True

    def __getitem__(self, key):
        return 'virtual'


class Defaulting(defaultdict):
    def __contains__(self, key):
        return True


claims = Claims(stored='real')
assert read(bag(claims), 'absent') == ''
assert read(bag(claims), '[absent]') == ''
assert 'absent' not in dict.keys(claims)
defaulting = Defaulting(list)
assert read(bag(defaulting), '[x]') == ''
assert read(bag(defaulting), 'x') == ''
assert len(dict.keys(defaulting)) == 0
");
    }

    private const string WatchedHelper = @"
class Watched(dict):
    writes = 0

    def __setitem__(self, key, value):
        Watched.writes += 1
        if Watched.writes > 40:
            raise AssertionError('notification storm')
        dict.__setitem__(self, key, value)

";

    private void AssertSelectionRoundTrips(string setup, Func<Selector> make, string optionsPath, string selectedPath, string expectation, bool viaObject = false, string? watch = null) {
        var notifications = 0;
        host.Run(() => {
            object context;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + BagHelpers + WatchedHelper + setup);
                if (viaObject) {
                    scope.Exec("holder = System.Collections.ArrayList()\nholder.Add(model)\n");
                    var holder = (ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!;
                    context = holder[0]!;
                }
                else {
                    context = PythonBinding.DictSource(scope.Get("model"));
                }
                PythonObjectProxy? inner = null;
                if (watch is not null) {
                    inner = (PythonObjectProxy)((PythonObjectProxy)context).GetAttribute(watch);
                    inner.PropertyChanged += (_, _) => {
                        if (++notifications > 40)
                            throw new InvalidOperationException("notification storm");
                    };
                }
                var selector = make();
                selector.DataContext = context;
                selector.SetBinding(ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding(optionsPath));
                selector.SetBinding(Selector.SelectedItemProperty, new System.Windows.Data.Binding(selectedPath));
                var window = new Window { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Content = selector };
                window.Show();
                try {
                    window.UpdateLayout();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    selector.SelectedIndex = 1;
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    scope.Exec(watch is null ? expectation + "\nassert 0 < Watched.writes < 10, Watched.writes\n" : expectation);
                }
                finally {
                    window.Close();
                    GC.KeepAlive(inner);
                    GC.KeepAlive(context);
                }
            }
        });
        Assert.True(watch is null || notifications is > 0 and < 20, $"notifications: {notifications}");
    }

    /// <summary>A combo box over <c>[options]</c> and <c>[choice]</c> takes a selection made from code without a notification loop.</summary>
    [Fact]
    public void ComboBoxSelectionThroughIndexerBindingsRoundTrips() {
        AssertSelectionRoundTrips("model = Watched(options=['x', 'y', 'z'], choice='x')", () => new ComboBox(), "[options]", "[choice]", "assert model['choice'] == 'y'");
    }

    /// <summary>A list box does the same.</summary>
    [Fact]
    public void ListBoxSelectionThroughIndexerBindingsRoundTrips() {
        AssertSelectionRoundTrips("model = Watched(options=['x', 'y', 'z'], choice='x')", () => new ListBox(), "[options]", "[choice]", "assert model['choice'] == 'y'");
    }

    /// <summary>A plain-name selection binding over an indexer items binding does too.</summary>
    [Fact]
    public void ComboBoxSelectionMixingNameAndIndexerBindingsRoundTrips() {
        AssertSelectionRoundTrips("model = Watched(options=['x', 'y', 'z'], choice='x')", () => new ComboBox(), "[options]", "choice", "assert model['choice'] == 'y'");
        AssertSelectionRoundTrips("model = Watched(options=['x', 'y', 'z'], choice='x')", () => new ComboBox(), "options", "[choice]", "assert model['choice'] == 'y'");
        AssertSelectionRoundTrips("model = Watched(options=['x', 'y', 'z'], choice='x')", () => new ComboBox(), "options", "choice", "assert model['choice'] == 'y'");
    }

    /// <summary>Integer, dict and nested values round-trip through the selection.</summary>
    [Fact]
    public void ComboBoxSelectionOfIntDictAndNestedValuesRoundTrips() {
        AssertSelectionRoundTrips("model = Watched(options=[1, 2, 3], choice=1)", () => new ComboBox(), "[options]", "[choice]", "assert model['choice'] == 2");
        AssertSelectionRoundTrips("model = Watched(options=[{'n': 1}, {'n': 2}], choice=None)", () => new ComboBox(), "[options]", "[choice]", "assert model['choice'] == {'n': 2}");
        AssertSelectionRoundTrips("model = {'inner': {'options': ['x', 'y'], 'choice': 'x'}}", () => new ComboBox(), "[inner][options]", "[inner][choice]", "assert model['inner']['choice'] == 'y', model", watch: "inner");
    }

    /// <summary>A dict held as an attribute of a plain object round-trips a selection too.</summary>
    [Fact]
    public void ComboBoxSelectionOnDictAttributeOfObjectRoundTrips() {
        AssertSelectionRoundTrips("model = Item('holder', 0)\nmodel.data = {'options': ['x', 'y', 'z'], 'choice': 'x'}", () => new ComboBox(), "data[options]", "data[choice]", "assert model.data['choice'] == 'y', model.data", viaObject: true, watch: "data");
    }

    /// <summary>A missing key by plain name finds no property, so FallbackValue applies; by indexer it reads null, so TargetNullValue applies.</summary>
    [Fact]
    public void MissingDictKeyAppliesFallbackByNameAndNullValueByIndexer() {
        Python(BagHelpers + @"
def show(path, **options):
    text = Controls.TextBlock()
    text.DataContext = bag({'a': 'x'})
    binding = Data.Binding(path)
    for name, value in options.items():
        setattr(binding, name, value)
    text.SetBinding(Controls.TextBlock.TextProperty, binding).UpdateTarget()
    return text.Text

assert show('missing', FallbackValue='fallback', TargetNullValue='null') == 'fallback'
assert show('[missing]', FallbackValue='fallback', TargetNullValue='null') == 'null'
assert show('[missing]', FallbackValue='fallback') == ''
");
    }

    /// <summary>Editing a <c>[key]</c> binding writes the dict, including a nested dict.</summary>
    [Fact]
    public void DictKeyEditsWriteBackThroughIndexer() {
        Python(BagHelpers + @"
data = {'a': 'alpha', 'inner': {'b': 'beta'}}
edit(data, '[a]', 'edited')
assert data['a'] == 'edited'
edit(data, '[inner][b]', 'changed')
assert data['inner']['b'] == 'changed'
edit(data, '[fresh]', 'created')
assert data['fresh'] == 'created'
");
    }

    /// <summary>Writing a key by plain name refreshes a <c>[key]</c> binding of the same key.</summary>
    [Fact]
    public void DictKeyWrittenByNameRefreshesIndexerBinding() {
        Python(BagHelpers + @"
data = {'a': 'alpha'}
source = bag(data)
by_name = Controls.TextBox()
by_name.DataContext = source
by_name.SetBinding(Controls.TextBox.TextProperty, Data.Binding('a'))
by_index = Controls.TextBox()
by_index.DataContext = source
by_index.SetBinding(Controls.TextBox.TextProperty, Data.Binding('[a]'))
assert by_index.Text == 'alpha'
by_name.Text = 'edited'
by_name.GetBindingExpression(Controls.TextBox.TextProperty).UpdateSource()
assert data['a'] == 'edited'
assert by_index.Text == 'edited', by_index.Text
");
    }

    /// <summary>A dict source reads back as the same dict; dicts passed as plain objects are not converted.</summary>
    [Fact]
    public void DictSourceReadsBackAsTheSameDictAndOtherDictsStayRaw() {
        Python(BagHelpers + @"
data = {'a': 'alpha'}
text = Controls.TextBlock()
text.DataContext = bag(data)
assert text.DataContext is data
tag = Controls.TextBlock()
tag.Tag = data
assert tag.Tag is data
");
        host.Run(() => {
            ArrayList holder;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "data = {'a': 1}\nholder = System.Collections.ArrayList()\nholder.Add(data)\nassert holder[0] is data\n");
                holder = (ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!;
            }
            Assert.IsNotType<PythonObjectProxy>(holder[0]);
            Assert.IsAssignableFrom<PyObject>(holder[0]);
        });
    }

    /// <summary>A dict subclass reached through a path lists its keys as an items source; a plain dict reached the same way is a key bag.</summary>
    [Fact]
    public void DictSubclassReachedThroughPathListsItsKeys() {
        Python(BagHelpers + @"
wrapper = Item('wrapper', 0)
wrapper.od = OrderedDict([('a', 1), ('b', 2)])
wrapper.dd = defaultdict(int, c=3)
wrapper.plain = {'k': 'v'}
assert read(wrapper, 'od.Count') == '2'
assert read(wrapper, 'dd.Count') == '1'
assert read(wrapper, 'plain.k') == 'v'
box = Controls.ListBox()
box.DataContext = wrapper
box.SetBinding(Controls.ListBox.ItemsSourceProperty, Data.Binding('od'))
assert [str(entry) for entry in box.Items] == ['a', 'b']
box.SetBinding(Controls.ListBox.ItemsSourceProperty, Data.Binding('dd'))
assert [str(entry) for entry in box.Items] == ['c']
");
    }

    /// <summary><c>DictSource</c> returns the property-bag proxy, not the raw Python object.</summary>
    [Fact]
    public void DictSourceReturnsAProxy() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec("data = {'a': 1}");
                Assert.IsType<PythonObjectProxy>(PythonBinding.DictSource(scope.Get("data")));
            }
        });
    }

    /// <summary>A dict key named <c>Item</c> binds by name and by index despite the proxy's own indexer.</summary>
    [Fact]
    public void DictKeyNamedItemBinds() {
        Python(BagHelpers + @"
data = {'Item': 'x'}
assert read(bag(data), 'Item') == 'x'
assert read(bag(data), '[Item]') == 'x'
");
    }

    /// <summary>Binding a name <c>Item</c> never trips over the proxy's indexer, before or after indexer bindings, on dicts and objects.</summary>
    [Fact]
    public void ItemNamedTwoWayBindingsWorkAfterIndexerAndMissingItemBindings() {
        Python(BagHelpers + @"
missing = Item('plain', 1)
assert read(missing, 'Item') == ''
assert read(bag({'a': 'x'}), '[a]') == 'x'
data = {'Item': 'x'}
edit(data, 'Item', 'y')
assert data['Item'] == 'y'
edit(data, '[Item]', 'z')
assert data['Item'] == 'z'
holder = Item('holder', 1)
holder.Item = 'attr'
editor = Controls.TextBox()
editor.DataContext = holder
editor.SetBinding(Controls.TextBox.TextProperty, Data.Binding('Item'))
expression = editor.GetBindingExpression(Controls.TextBox.TextProperty)
expression.UpdateTarget()
assert editor.Text == 'attr'
editor.Text = 'edited'
expression.UpdateSource()
assert holder.Item == 'edited'
");
    }

    /// <summary>The indexer's CLR name is not a binding path: a dict without that key reads empty, and a later dict with that key binds it.</summary>
    [Fact]
    public void IndexerClrNameIsNotABindingPath() {
        Python(BagHelpers + @"
assert read(bag({'a': 'x'}), 'DictKeys') == ''
assert read(bag({'DictKeys': 'real'}), 'DictKeys') == 'real'
assert read(bag({'DictKeys': 'real'}), '[DictKeys]') == 'real'
assert read(Item('plain', 1), 'DictKeys') == ''
");
    }

    /// <summary>A listener that rewrites the value during its notification still lets earlier listeners see the final value, and unchanged rewrites do not notify again.</summary>
    [Fact]
    public void ReentrantWriteDuringNotificationDeliversTheFinalValue() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec("data = {'a': 'start'}");
                var proxy = PythonBinding.DictSource(scope.Get("data"));
                var seenByFirst = new List<string?>();
                var normalized = false;
                proxy.PropertyChanged += (_, e) => {
                    if (e.PropertyName == "a")
                        seenByFirst.Add((string?)proxy.GetAttribute("a"));
                };
                proxy.PropertyChanged += (_, e) => {
                    if (e.PropertyName == "a" && !normalized) {
                        normalized = true;
                        proxy["a"] = "normalized";
                    }
                };
                proxy["a"] = "first";
                Assert.Equal("normalized", seenByFirst.Last());
                Assert.InRange(seenByFirst.Count, 2, 4);
                var before = seenByFirst.Count;
                proxy.PropertyChanged += (_, e) => {
                    if (e.PropertyName == "a")
                        proxy["a"] = "normalized";
                };
                proxy["a"] = "normalized";
                Assert.True(seenByFirst.Count - before <= 2);
            }
        });
    }

    /// <summary>The indexer's CLR name, absent as a key, falls back like any missing plain-name key.</summary>
    [Fact]
    public void MissingIndexerClrNameAppliesFallbackValue() {
        Python(BagHelpers + @"
def show(source, path, **options):
    text = Controls.TextBlock()
    text.DataContext = source
    binding = Data.Binding(path)
    for name, value in options.items():
        setattr(binding, name, value)
    text.SetBinding(Controls.TextBlock.TextProperty, binding).UpdateTarget()
    return text.Text

assert show(bag({'a': 'x'}), 'DictKeys', FallbackValue='fallback', TargetNullValue='null') == 'fallback'
assert show(Item('plain', 1), 'DictKeys', FallbackValue='fallback', TargetNullValue='null') == 'fallback'
assert show(bag({'DictKeys': 'real'}), 'DictKeys', FallbackValue='fallback') == 'real'
");
    }

    /// <summary>A reentrant write that changes the Python type notifies again; the same type and value does not; a missing key is not read.</summary>
    [Fact]
    public void ReentrantWriteChangeDetectionComparesTypesAndSkipsMissingKeys() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + BagHelpers + @"
calls = []
data = defaultdict(lambda: calls.append('factory') or 'made')
data['a'] = 'start'
");
                var proxy = PythonBinding.DictSource(scope.Get("data"));
                void AssertFinal(object first, object second, object expected, bool notifiesAgain) {
                    var seen = new List<object?>();
                    var rewritten = false;
                    PropertyChangedEventHandler recorder = (_, e) => {
                        if (e.PropertyName == "a")
                            seen.Add(proxy.GetAttribute("a"));
                    };
                    PropertyChangedEventHandler rewriter = (_, e) => {
                        if (e.PropertyName == "a" && !rewritten) {
                            rewritten = true;
                            proxy["a"] = second;
                        }
                    };
                    proxy.PropertyChanged += recorder;
                    proxy.PropertyChanged += rewriter;
                    proxy["a"] = first;
                    proxy.PropertyChanged -= recorder;
                    proxy.PropertyChanged -= rewriter;
                    Assert.Equal(expected, seen.Last());
                    Assert.Equal(notifiesAgain ? 2 : 1, seen.Count);
                }
                AssertFinal(1, true, true, true);
                AssertFinal(true, 1, 1, true);
                AssertFinal(1, 1.0, 1.0, true);
                AssertFinal("y", "y", "y", false);

                scope.Exec("calls.clear()\ndel data['a']");
                var deleted = false;
                proxy.PropertyChanged += (_, e) => {
                    if (e.PropertyName == "a" && !deleted) {
                        deleted = true;
                        scope.Exec("del data['a']");
                        proxy["a"] = "again";
                    }
                };
                proxy["a"] = "first";
                scope.Exec("assert calls == [], calls");
            }
        });
    }

    /// <summary>A <c>DictKeys</c> key created after the name was first absent reads once: a generator keeps its items and a list binds whole.</summary>
    [Fact]
    public void IndexerClrNameKeyCreatedLaterReadsOnce() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + BagHelpers + "data = {'a': 'x'}");
                var proxy = PythonBinding.DictSource(scope.Get("data"));
                var descriptors = ((ICustomTypeDescriptor)proxy).GetProperties();
                var descriptor = descriptors.Find("DictKeys", false)!;
                Assert.Same(System.Windows.DependencyProperty.UnsetValue, descriptor.GetValue(proxy));
                scope.Exec("data['DictKeys'] = (i for i in range(3))");
                Assert.Equal(3, ((IList)descriptor.GetValue(proxy)!).Count);
                scope.Exec("data['DictKeys'] = [1, 2]");
                Assert.Equal(2, ((IList)descriptor.GetValue(proxy)!).Count);
            }
        });
    }

    /// <summary>Only dict sources have keys: another object's indexer paths read as empty.</summary>
    [Fact]
    public void ObjectSourceIndexerPathsReadAsEmpty() {
        Python(@"
item = Item('x', 1)
assert read(item, 'name') == 'x'
assert read(item, '[name]') == ''
assert read(item, '[__class__]') == ''
");
    }

    /// <summary>A <c>[key]</c> path works on a dict inside a list reached from an object source.</summary>
    [Fact]
    public void DictInListItemReadsByIndexer() {
        Python(BagHelpers + @"
wrapper = Item('wrapper', 0)
wrapper.records = [{'name': 'first'}, {'name': 'second'}]
assert read(wrapper, 'records[1][name]') == 'second'
assert read(wrapper, 'records[0].name') == 'first'
");
    }

    /// <summary>Sets and generators are copied into a source; tuples bind read-only.</summary>
    [Fact]
    public void NonSequenceIterablesAreCopiedAndTuplesAreReadOnly() {
        Python(@"
box = Controls.ListBox()
values = {'one', 'two'}
box.ItemsSource = values
assert box.Items.Count == 2
assert box.ItemsSource is values

box.ItemsSource = (x for x in range(3))
assert box.Items.Count == 3

box.ItemsSource = ('a', 'b')
assert box.Items.Count == 2
assert box.Items[1] == 'b'
");
    }

    /// <summary>Iterables read through a property path reach WPF as snapshot lists, never as raw Python objects.</summary>
    [Fact]
    public void IterablesReadThroughPropertyPathsBecomeLists() {
        Python(@"
class Bag(object):
    def __iter__(self):
        return iter(['p', 'q', 'r'])

class Model(object):
    def __init__(self):
        self.tags = {'a', 'b'}
        self.span = range(4)
        self.view = {'x': 1, 'y': 2}.values()
        self.bag = Bag()

model = Model()
assert read(model, 'tags.Count') == '2'
assert read(model, 'span.Count') == '4'
assert read(model, 'view.Count') == '2'
assert read(model, 'bag.Count') == '3'

box = Controls.ListBox()
box.DataContext = model
box.SetBinding(Controls.ItemsControl.ItemsSourceProperty, Data.Binding('tags')).UpdateTarget()
assert box.Items.Count == 2
");
    }

    /// <summary>Insert follows the IList contract: indexes from 0 to Count are valid, anything else throws.</summary>
    [Fact]
    public void InsertRejectsIndexesOutsideTheList() {
        host.Run(() => {
            IList list;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "holder = System.Collections.ArrayList()\nholder.Add(Controls.ListBox())\nholder[0].ItemsSource = ['a', 'b']\n");
                var box = (System.Windows.Controls.ListBox)((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
                list = (IList)box.ItemsSource;
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => list.Insert(-1, "x"));
            Assert.Throws<ArgumentOutOfRangeException>(() => list.Insert(list.Count + 1, "x"));
            Assert.Equal(2, list.Count);
            list.Insert(2, "c");
            list.Insert(0, "z");
            Assert.Equal(new object[] { "z", "a", "b", "c" }, list.Cast<object>().ToArray());
        });
    }

    /// <summary>Proxies of hashable objects follow Python equality and hashing; proxies of unhashable objects stay identity based.</summary>
    [Fact]
    public void ProxyEqualityFollowsPythonForHashableObjectsOnly() {
        host.Run(() => {
            IList list;
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "P = namedtuple('P', 'x y')\nvalues = [P(1, 2), P(1, 2), P(3, 4), Item('a', 1), Item('a', 1)]\nholder = System.Collections.ArrayList()\nholder.Add(Controls.ListBox())\nholder[0].ItemsSource = values\n");
                var box = (System.Windows.Controls.ListBox)((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
                list = (IList)box.ItemsSource;
            }
            Assert.Equal(list[0], list[1]);
            Assert.Equal(list[0]!.GetHashCode(), list[1]!.GetHashCode());
            Assert.NotEqual(list[0], list[2]);
            var keyed = new Dictionary<object, int> { [list[0]!] = 7 };
            Assert.Equal(7, keyed[list[1]!]);
            Assert.NotEqual(list[3], list[4]);
            Assert.Equal(list[3], list[3]);
        });
    }

    /// <summary>Proxies take the GIL themselves when WPF calls them from code that released it.</summary>
    [Fact]
    public async Task ProxiesTakeTheGilForCallersThatReleasedIt() {
        IList? list = null;
        object? item = null;
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + "values = [Item('a', 1), Item('b', 2)]\nholder = System.Collections.ArrayList()\nholder.Add(Controls.ListBox())\nholder[0].ItemsSource = values\n");
                var box = (System.Windows.Controls.ListBox)((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
                list = (IList)box.ItemsSource;
            }
            Assert.Equal(2, list.Count);
            item = list[1];
            Assert.Equal("b", TypeDescriptor.GetProperties(item!)["name"]!.GetValue(item));
        });

        var worker = Task.Run(() => {
            Assert.Equal(2, list!.Count);
            Assert.Equal(1, list.IndexOf(item));
            Assert.Equal(2, TypeDescriptor.GetProperties(item!)["count"]!.GetValue(item));
            Assert.False(string.IsNullOrEmpty(item!.ToString()));
        });
        var finished = await Task.WhenAny(worker, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(finished == worker, "Proxy access without the GIL deadlocked.");
        await worker;
    }

    /// <summary>Registered adapter hooks map Python models to native models and back.</summary>
    [Fact]
    public void AdapterHooksMapModelsBothWays() {
        Python(@"
from PyRevitLabs.PyRevit.Forms.Binding import BindingModel, PythonBinding

class Marked(object):
    pass

marked = Marked()
native = BindingModel.Create()
models = {}

def adapt(value):
    if isinstance(value, Marked):
        models[native] = value
        return native
    return None

PythonBinding.Register(adapt, models.get)
try:
    text = Controls.TextBlock()
    text.DataContext = marked
    assert text.DataContext is marked
    plain = Item('p', 1)
    text.DataContext = plain
    assert text.DataContext is plain
finally:
    PythonBinding.Register(None, None)
");
    }

    /// <summary>Registering the conversions a second time keeps the adapter hooks.</summary>
    [Fact]
    public void RegisteringConversionsAgainKeepsTheHooks() {
        Python(@"
from PyRevitLabs.PyRevit.Forms.Binding import BindingModel, PythonBinding

class Marked(object):
    pass

marked = Marked()
native = BindingModel.Create()
models = {}

def adapt(value):
    if isinstance(value, Marked):
        models[native] = value
        return native
    return None

PythonBinding.Register(adapt, models.get)
try:
    PythonBinding.RegisterConversions()
    text = Controls.TextBlock()
    text.DataContext = marked
    assert text.DataContext is marked
    assert native in models
finally:
    PythonBinding.Register(None, None)
");
    }

    /// <summary>A controller converts to its native root wherever a typed WPF target expects one.</summary>
    [Fact]
    public void ControllersConvertToTheirNativeRootForTypedTargets() {
        Python(@"
from System.Windows import DependencyObject, Interop
from PyRevitLabs.PyRevit.Forms.Binding import PythonBinding


class Controller(object):
    root_type = Window

    def __init__(self):
        self.root = shown(Controls.Grid())


class Other(object):
    pass


PythonBinding.RegisterRoots(
    lambda cls: clr.GetClrType(cls.root_type) if hasattr(cls, 'root_type') else None,
    lambda value: getattr(value, 'root', None),
)
try:
    parent = Controller()
    child = Window()
    child.Owner = parent
    assert System.Object.ReferenceEquals(child.Owner, parent.root)
    helper = Interop.WindowInteropHelper(parent)
    assert helper.Handle == Interop.WindowInteropHelper(parent.root).Handle
    Controls.Grid.SetRow(parent, 2)
    assert Controls.Grid.GetRow(parent.root) == 2
    holder = Controls.Border()
    holder.Tag = parent
    assert holder.Tag is parent
    try:
        child.Owner = Other()
        raise AssertionError('a plain object became a Window')
    except TypeError:
        pass
    try:
        Controls.TextBlock().Text = parent
        raise AssertionError('a controller became a string')
    except TypeError:
        pass
finally:
    PythonBinding.RegisterRoots(None, None)
    child.Close()
    parent.root.Close()
");
    }

    /// <summary>Elements carrying a <c>PythonEvents.Hook</c> reach their callback for every template instance, including ContextMenus.</summary>
    [Fact]
    public void HookedElementsReachTheirCallbackForEveryTemplateInstance() {
        Python(@"
from PyRevitLabs.PyRevit.Forms.Binding import PythonEvents

seen = []
PythonEvents.Attach('probe-key', lambda element: seen.append(element))
try:
    template = Markup.XamlReader.Parse(
        '<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" '
        'xmlns:e=""clr-namespace:PyRevitLabs.PyRevit.Forms.Binding;assembly=pyRevitLabs.PyRevit.Forms.Binding"">'
        '<TextBlock><TextBlock.ContextMenu><ContextMenu>'
        '<MenuItem Header=""Do"" e:PythonEvents.Hook=""probe-key""/>'
        '</ContextMenu></TextBlock.ContextMenu></TextBlock></DataTemplate>'
    )
    first = template.LoadContent()
    second = template.LoadContent()
    assert len(seen) == 2
    assert System.Object.ReferenceEquals(seen[0], first.ContextMenu.Items[0])
    assert System.Object.ReferenceEquals(seen[1], second.ContextMenu.Items[0])
    PythonEvents.Detach('probe-key')
    template.LoadContent()
    assert len(seen) == 2
finally:
    PythonEvents.Detach('probe-key')
");
    }

    /// <summary>A bound property is read once per binding, so a one-shot generator binds all its items.</summary>
    [Fact]
    public void BoundPropertyIsReadOncePerBinding() {
        Python(@"
reads = {'gen_attr': 0, 'label': 0}

class Model(object):
    def __init__(self):
        self._g = (i for i in range(3))

    @property
    def gen_attr(self):
        reads['gen_attr'] += 1
        return self._g

    @property
    def label(self):
        reads['label'] += 1
        return 'items'

panel = Controls.StackPanel()
text = Controls.TextBlock()
text.SetBinding(Controls.TextBlock.TextProperty, Data.Binding('label'))
box = Controls.ListBox()
box.SetBinding(Controls.ItemsControl.ItemsSourceProperty, Data.Binding('gen_attr'))
panel.Children.Add(text)
panel.Children.Add(box)
panel.DataContext = Model()
window = shown(panel)
try:
    assert box.Items.Count == 3, box.Items.Count
    assert text.Text == 'items', text.Text
    assert reads == {'gen_attr': 1, 'label': 1}, reads
finally:
    window.Close()
");
    }

    /// <summary>An equal hashable object assigned as <c>SelectedItem</c> selects the matching item of a Python list.</summary>
    [Fact]
    public void SelectedItemMatchesAnEqualItemOfAPythonList() {
        Python(@"
class Key(object):
    def __init__(self, k):
        self.k = k

    def __eq__(self, o):
        return isinstance(o, Key) and o.k == self.k

    def __ne__(self, o):
        return not self.__eq__(o)

    def __hash__(self):
        return hash(self.k)

box = Controls.ListBox()
box.ItemsSource = [Key(1), Key(2), Key(3)]
window = shown(box)
try:
    box.SelectedItem = Key(2)
    assert box.SelectedIndex == 1, box.SelectedIndex
finally:
    window.Close()
");
    }

    private const string KeyClass = @"
class Key(object):
    def __init__(self, k):
        self.k = k

    def __eq__(self, o):
        return isinstance(o, Key) and o.k == self.k

    def __ne__(self, o):
        return not self.__eq__(o)

    def __hash__(self):
        return hash(self.k)
";

    /// <summary>The same Python object wins over an earlier equal one in <c>IndexOf</c> and <c>Remove</c>.</summary>
    [Fact]
    public void ListLookupPrefersTheSameObjectOverAnEqualOne() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + KeyClass + "first, second = Key(2), Key(2)\nvalues = [first, second]\nholder = System.Collections.ArrayList()\nholder.Add(Controls.ListBox())\nholder[0].ItemsSource = values\n");
                var box = (System.Windows.Controls.ListBox)((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
                var list = (IList)box.ItemsSource;
                var second = list[1];
                Assert.Equal(1, list.IndexOf(second));
                Assert.True(list.Contains(second));
                list.Remove(second);
                scope.Exec("assert len(values) == 1 and values[0] is first, values");
            }
        });
    }

    /// <summary>Looking up an equal object compares Python items directly, so a generator in the list is not consumed.</summary>
    [Fact]
    public void EqualityLookupDoesNotConvertItems() {
        host.Run(() => {
            using (Py.GIL()) {
                using var scope = Py.CreateScope();
                scope.Exec(Common + KeyClass + "gen = (i for i in range(3))\nvalues = [gen, Key(2)]\nholder = System.Collections.ArrayList()\nholder.Add(Key(2))\n");
                var probe = ((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0];
                IList list = PythonBinding.ListSource(scope.Get("values"));
                Assert.Equal(1, list.IndexOf(probe));
                scope.Exec("assert next(gen) == 0");
            }
        });
    }

    /// <summary>An attribute whose getter fails is still bound, and shows its value once the getter works.</summary>
    [Fact]
    public void FailingGetterStillEstablishesTheBinding() {
        Python(@"
class Model(object):
    def __init__(self):
        self.ready = False

    def __getattr__(self, name):
        if name != 'late':
            raise AttributeError(name)
        if not self.ready:
            raise ValueError('not ready')
        return 'value'

model = Model()
text = Controls.TextBlock()
text.DataContext = model
expression = text.SetBinding(Controls.TextBlock.TextProperty, Data.Binding('late'))
expression.UpdateTarget()
assert text.Text == ''
model.ready = True
expression.UpdateTarget()
assert text.Text == 'value', text.Text
");
    }

    /// <summary>After the first read a binding reads live: <c>UpdateTarget</c> and a two-way write see current values, and a <c>__getattr__</c> attribute is read once.</summary>
    [Fact]
    public void BindingReadsAfterTheFirstAreLive() {
        Python(@"
reads = {'dynamic': 0}

class Model(object):
    def __init__(self):
        self.name = 'first'

    def __getattr__(self, name):
        if name != 'dynamic':
            raise AttributeError(name)
        reads['dynamic'] += 1
        return 'from getattr'

model = Model()
text = Controls.TextBlock()
text.DataContext = model
expression = text.SetBinding(Controls.TextBlock.TextProperty, Data.Binding('name'))
expression.UpdateTarget()
assert text.Text == 'first'
model.name = 'second'
expression.UpdateTarget()
assert text.Text == 'second', text.Text

editor = Controls.TextBox()
editor.DataContext = model
binding = Data.Binding('name')
binding.Mode = Data.BindingMode.TwoWay
edited = editor.SetBinding(Controls.TextBox.TextProperty, binding)
editor.Text = 'written'
edited.UpdateSource()
edited.UpdateTarget()
assert model.name == 'written' and editor.Text == 'written', (model.name, editor.Text)

dynamic = Controls.TextBlock()
dynamic.DataContext = model
dynamic.SetBinding(Controls.TextBlock.TextProperty, Data.Binding('dynamic'))
assert dynamic.Text == 'from getattr'
assert reads['dynamic'] == 1, reads
");
    }

    /// <summary>A descriptor reads once whichever of its type or value is asked first, and a value held for its type is not served after the dispatcher moves on.</summary>
    [Fact]
    public void DescriptorHoldsItsFirstReadOnlyBriefly() {
        PyModule? scope = null;
        object? proxy = null;
        PropertyDescriptor? descriptor = null;
        try {
            host.Run(() => {
                using (Py.GIL()) {
                    scope = Py.CreateScope();
                    scope.Exec(Common + "reads = {'n': 0}\nclass Model(object):\n    def __init__(self):\n        self.value = 1\n    @property\n    def counted(self):\n        reads['n'] += 1\n        return reads['n']\nholder = System.Collections.ArrayList()\nholder.Add(Model())\nmodel = holder[0]\n");
                    proxy = ((ArrayList)scope.Get("holder").AsManagedObject(typeof(ArrayList))!)[0]!;
                }
                var counted = TypeDescriptor.GetProperties(proxy)["counted"]!;
                Assert.Equal(1, counted.GetValue(proxy));
                Assert.Equal(typeof(int), counted.PropertyType);
                using (Py.GIL())
                    Assert.Equal(1, scope!.Eval<int>("reads['n']"));
                descriptor = TypeDescriptor.GetProperties(proxy)["value"]!;
                Assert.Equal(typeof(int), descriptor.PropertyType);
            });
            host.Run(() => {
                using (Py.GIL())
                    scope!.Exec("model.value = 2");
            });
            host.Run(() => Assert.Equal(2, descriptor!.GetValue(proxy)));
        }
        finally {
            host.Run(() => {
                using (Py.GIL())
                    scope?.Dispose();
            });
        }
    }
}
