"""The small set for choosing settings: other pads and wording than the exam and the training examples."""
from dsl import *
X = Requests(); q = X.ask

X.on("Office move",
 ("note", "New address", "Harbour Street 12, third floor. Keys from Mrs. Conti."),
 ("tasklist", "Movers", "[ ] Get two offers\n[ ] Label the boxes\n[x] Tell the bank"),
 ("bullets", "Desk plan", "- Window: Ines\n- Door: Paul\n- Corner: printer"),
 ("note", "Internet", "Provider switches the line on the 12th. Until then use phones."))
q("color", "Turn the internet card yellow", color("c4", "yellow"))
q("delete", "Desk plan is obsolete, remove it", delete("c3"))
q("task", "Boxes have their labels", task("c2", "Label the boxes"))
q("edit", "Paul sits in the corner and the printer at the door, change @Desk plan", edit("c3", text="- Window: Ines\n- Door: printer\n- Corner: Paul"), at="c3")
q("edit", "Give @Internet the title Phone and internet", edit("c4", title="Phone and internet"), at="c4")
q("add", "Note that the lift is out of order until May", add("note", "lift", "may"))
q("add", "Checklist please: hang the sign, test the alarm", add("tasklist", "sign", "alarm"))
q("connect", "A line between the movers and the new address", connect("c2", "c1"))
q("move", "@Movers one step left", move("c2", "left"), at="c2")
q("arrange", "Put @New address, @Movers, @Desk plan and @Internet in a grid", arrange("c1 c2 c3 c4", "grid"), at="c1 c2 c3 c4")
q("question", "Who has the keys?", says=["conti"])
q("question", "How far is the moon?")
q("fold", "Fold the desk plan", fold("c3"))
q("ai", "Summarize @Internet", ai("c4", "summarize"), at="c4")
q("ai", "I want the new address card in Arabic", ai("c1", "translate", "arabic"))
q("write", "Write an email that tells our clients about the new address", write("mail|email", "address"))
q("pad", "New pad: Furniture", pad("Furniture"))
q("open", "Bring up my Contracts pad", open_("Contracts"))
q("rename", "Call the pad Harbour Street", rename("Harbour Street"))
q("search", "Find 'parking permit' anywhere in my pads", search("parking"))
q("timer", "Timer, 5 minutes", timer(5))
q("remind", "Remind me on Tuesday at 2 pm to fetch the keys", remind("Tuesday at 2 pm", "key"))
q("event", "Movers come on 9 May at 7 am, calendar please", event("9 May at 7 am", "mover"))
q("theme", "Dark theme", theme("dark"))
q("export", "Make a picture of this pad", export())
q("vague", "Fix it")
q("two", "Colour @Movers green and tick the two offers", color("c2", "green"), task("c2", "Get two offers"), at="c2")
q("two", "Delete the internet card and remind me tomorrow at noon to call the provider", delete("c4"), remind("tomorrow at noon", "provider|call"))
q("two", "Rename the pad to Moving day and fold the movers", rename("Moving day"), fold("c2"))
q("write", "Think of a funny speech for the housewarming", write("speech"))

X.on("مكتبة الحي",
 ("note", "مواعيد العمل", "من التاسعة إلى الخامسة، والجمعة مغلق."),
 ("tasklist", "مهام الأسبوع", "[ ] ترتيب الرفوف\n[ ] طباعة البطاقات\n[x] الرد على البريد"),
 ("bullets", "كتب مطلوبة", "- الأيام\n- رجال في الشمس"),
 ("note", "التبرعات", "وصلنا 1200 جنيه هذا الشهر."))
q("color", "لوّن التبرعات بالأخضر", color("c4", "green"))
q("task", "رتّبت الرفوف", task("c2", "ترتيب الرفوف"))
q("task", "خلصت طباعة البطاقات", task("c2", "طباعة البطاقات"))
q("edit", "زد 'موسم الهجرة' على @كتب مطلوبة", edit("c3", text="- الأيام\n- رجال في الشمس\n- موسم الهجرة"), at="c3")
q("delete", "احذف @مواعيد العمل", delete("c1"), at="c1")
q("add", "دوّن أن المتطوعة سارة تأتي يوم الثلاثاء", add("note", "ساره|سارة"))
q("connect", "صِل التبرعات بالكتب المطلوبة", connect("c4", "c3"))
q("move", "ارفع @التبرعات إلى أعلى", move("c4", "up"), at="c4")
q("question", "كم وصلنا من التبرعات؟", says=["1200|١٢٠٠"])
q("ai", "ترجم مواعيد العمل للإنجليزية", ai("c1", "translate", "english"))
q("write", "اكتب إعلانا عن يوم القراءة", write("اعلان|إعلان"))
q("pad", "اعمل لوحة اسمها المتطوعون", pad("المتطوعون"))
q("open", "روح للوحة الميزانية", open_("الميزانية"))
q("search", "شوف لو كتبت حاجة عن الخزنة في أي لوحة", search("خزن"))
q("timer", "مؤقت نصف ساعة", timer(30))
q("remind", "نبّهني غدا الساعة 10 صباحا أن أطبع البطاقات", remind("غدا الساعة 10 صباحا", "بطاق"))
q("event", "سجّل في التقويم اجتماع المتطوعين يوم الأربعاء الساعة 5 مساء", event("الأربعاء الساعة 5 مساء", "متطوع"))
q("theme", "عايز الوضع الليلي", theme("dark"))
q("vague", "عدّلها")
q("two", "احذف التبرعات واطوِ كتب مطلوبة", delete("c4"), fold("c3"))
if __name__ == "__main__": X.save("tuning.jsonl")
