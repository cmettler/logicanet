# Names the printer must quote.
inner(1); inner(2);
order(x) :- inner(x), x > 1;
Test(x) :- order(x), inner(x);
